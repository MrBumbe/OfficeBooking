using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Policies;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Bookings;

/// <summary>
/// Read side of "My bookings" (T16, ADR-035): the signed-in user's own bookings – upcoming and history – and whether each
/// one can still be cancelled or rescheduled. Only ever returns bookings of the current user.
/// </summary>
public interface IMyBookingsQueries
{
    /// <summary>One page (1-based; out-of-range pages are clamped) of <paramref name="tab"/>.</summary>
    Task<MyBookingsList> GetAsync(MyBookingsTab tab, int page = 1, CancellationToken cancellationToken = default);

    /// <summary>One of the user's own bookings, or <c>null</c> when it does not exist or belongs to someone else.</summary>
    Task<MyBookingDetails?> GetBookingAsync(Guid bookingId, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IMyBookingsQueries"/>
public sealed class MyBookingsQueries(
    IAppDbContext db,
    ICurrentActor actor,
    IAccessScope scope,
    IBookingPolicyResolver policies,
    IClock clock) : IMyBookingsQueries
{
    public const int PageSize = 20;

    public async Task<MyBookingsList> GetAsync(MyBookingsTab tab, int page = 1, CancellationToken cancellationToken = default)
    {
        if (actor.UserId is not { } userId)
        {
            return new MyBookingsList(tab, [], 0, 0, 1, PageSize);
        }

        var now = clock.UtcNow;
        var mine = db.Bookings.Where(b => b.UserId == userId);
        var upcoming = mine.Where(b => b.Status == BookingStatus.Active && b.EndUtc > now);
        var history = mine.Where(b => b.Status != BookingStatus.Active || b.EndUtc <= now);

        var upcomingCount = await upcoming.CountAsync(cancellationToken).ConfigureAwait(false);
        var historyCount = await history.CountAsync(cancellationToken).ConfigureAwait(false);
        var total = tab == MyBookingsTab.Upcoming ? upcomingCount : historyCount;
        var pageCount = Math.Max(1, (total + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 1, pageCount);

        var ordered = tab == MyBookingsTab.Upcoming
            ? upcoming.OrderBy(b => b.StartUtc).ThenBy(b => b.Id)
            : history.OrderByDescending(b => b.StartUtc).ThenBy(b => b.Id);

        // Tracked on purpose: the row version is a shadow property only available through the change tracker.
        var bookings = await ordered.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(cancellationToken).ConfigureAwait(false);
        var items = await ToItemsAsync(bookings, userId, now, cancellationToken).ConfigureAwait(false);
        return new MyBookingsList(tab, items, upcomingCount, historyCount, page, PageSize);
    }

    public async Task<MyBookingDetails?> GetBookingAsync(Guid bookingId, CancellationToken cancellationToken = default)
    {
        if (actor.UserId is not { } userId)
        {
            return null;
        }

        var booking = await db.Bookings
            .FirstOrDefaultAsync(b => b.Id == bookingId && b.UserId == userId, cancellationToken)
            .ConfigureAwait(false);
        if (booking is null)
        {
            return null;
        }

        var items = await ToItemsAsync([booking], userId, clock.UtcNow, cancellationToken).ConfigureAwait(false);
        if (items.Count == 0)
        {
            return null;
        }

        var item = items[0];
        var policy = (await policies.GetEffectivePolicyAsync(item.SiteId, cancellationToken).ConfigureAwait(false)).Policy;
        return new MyBookingDetails(item, CurrentRequest(policy, item.StartLocal, item.EndLocal));
    }

    /// <summary>
    /// The booking request that reproduces a booking's local times under <paramref name="policy"/>: a matching allowed
    /// slot (full day, morning, afternoon), else custom times when the policy allows them, else the first allowed slot on
    /// the same date.
    /// </summary>
    public static BookingRequest CurrentRequest(BookingPolicy policy, DateTime startLocal, DateTime endLocal)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var date = DateOnly.FromDateTime(startLocal);
        var start = TimeOnly.FromDateTime(startLocal);
        var end = TimeOnly.FromDateTime(endLocal);
        var sameDay = DateOnly.FromDateTime(endLocal) == date;

        (BookingSlot Slot, TimeOnly Start, TimeOnly End)[] named =
        [
            (BookingSlot.FullDay, policy.WorkdayStart, policy.WorkdayEnd),
            (BookingSlot.Morning, policy.WorkdayStart, policy.HalfDaySplit),
            (BookingSlot.Afternoon, policy.HalfDaySplit, policy.WorkdayEnd),
        ];

        foreach (var (slot, from, to) in named)
        {
            if (sameDay && start == from && end == to && policy.IsSlotAllowed(slot))
            {
                return new BookingRequest(slot, date);
            }
        }

        if (sameDay && start < end && policy.IsSlotAllowed(BookingSlot.Custom))
        {
            return BookingRequest.Custom(date, start, end);
        }

        var first = named.Select(n => n.Slot).FirstOrDefault(policy.IsSlotAllowed, BookingSlot.Custom);
        return first == BookingSlot.Custom
            ? BookingRequest.Custom(date, policy.WorkdayStart, policy.WorkdayEnd)
            : new BookingRequest(first, date);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private async Task<List<MyBookingItem>> ToItemsAsync(
        List<Booking> bookings, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (bookings.Count == 0)
        {
            return [];
        }

        var deskIds = bookings.Select(b => b.DeskId).Distinct().ToList();
        var desks = await (
                from d in db.Desks.AsNoTracking()
                join a in db.Areas on d.AreaId equals a.Id
                join f in db.Floors on a.FloorId equals f.Id
                join bu in db.Buildings on f.BuildingId equals bu.Id
                join s in db.Sites on d.SiteId equals s.Id
                where deskIds.Contains(d.Id)
                select new DeskRow(d.Id, d.Code, d.Name, a.Name, f.Id, f.Name, bu.Name, s.Id, s.Name, s.TimeZoneId))
            .ToDictionaryAsync(d => d.Id, cancellationToken)
            .ConfigureAwait(false);

        // The cancellation cutoff only matters for changeable bookings; resolve each site's policy once.
        var cutoffs = new Dictionary<Guid, BookingPolicy>();
        foreach (var siteId in bookings
                     .Where(b => b.Status == BookingStatus.Active && b.EndUtc > now && desks.ContainsKey(b.DeskId))
                     .Select(b => desks[b.DeskId].SiteId)
                     .Distinct())
        {
            cutoffs[siteId] = (await policies.GetEffectivePolicyAsync(siteId, cancellationToken).ConfigureAwait(false)).Policy;
        }

        var items = new List<MyBookingItem>(bookings.Count);
        foreach (var booking in bookings)
        {
            if (!desks.TryGetValue(booking.DeskId, out var desk))
            {
                continue; // FK guarantees the desk; defensive only
            }

            var zone = TimeZoneInfo.FindSystemTimeZoneById(desk.TimeZoneId);
            var state = StateOf(booking, now);
            var (canChange, reason) = state is MyBookingState.Upcoming or MyBookingState.InProgress
                ? ChangeRule(booking, desk.SiteId, userId, cutoffs[desk.SiteId], now)
                : (false, null);

            items.Add(new MyBookingItem(
                booking.Id,
                desk.Id,
                desk.Code,
                desk.Name,
                desk.AreaName,
                desk.FloorId,
                desk.FloorName,
                desk.BuildingName,
                desk.SiteId,
                desk.SiteName,
                desk.TimeZoneId,
                TimeZoneInfo.ConvertTime(booking.StartUtc, zone).DateTime,
                TimeZoneInfo.ConvertTime(booking.EndUtc, zone).DateTime,
                state,
                booking.CancelledAt is { } cancelled ? TimeZoneInfo.ConvertTime(cancelled, zone).DateTime : null,
                booking.CancelledByUserId is { } by && by != booking.UserId,
                RowVersions.Get(db.Bookings.Entry(booking)),
                canChange,
                reason)
            {
                GuestName = booking.GuestName,
                GuestCompany = booking.GuestCompany,
            });
        }

        return items;
    }

    /// <summary>Same rule as <see cref="BookingService"/>: owners are bound by the cutoff, managers of the site are not.</summary>
    private (bool CanChange, string? Reason) ChangeRule(Booking booking, Guid siteId, Guid userId, BookingPolicy policy, DateTimeOffset now)
    {
        if (BookingAccess.RoleFor(scope, userId, booking.UserId, siteId) == BookingActorRole.Manager)
        {
            return (true, null);
        }

        var violations = policy.EvaluateCancellation(booking, now);
        return violations.Count == 0 ? (true, null) : (false, violations[0].Message);
    }

    private static MyBookingState StateOf(Booking booking, DateTimeOffset now) => booking.Status switch
    {
        BookingStatus.Cancelled => MyBookingState.Cancelled,
        BookingStatus.NoShow => MyBookingState.NoShow,
        BookingStatus.Completed => MyBookingState.Completed,
        _ when booking.EndUtc <= now => MyBookingState.Completed,
        _ when booking.StartUtc <= now => MyBookingState.InProgress,
        _ => MyBookingState.Upcoming,
    };

    private sealed record DeskRow(
        Guid Id, string Code, string? Name, string AreaName, Guid FloorId, string FloorName, string BuildingName,
        Guid SiteId, string SiteName, string TimeZoneId);
}
