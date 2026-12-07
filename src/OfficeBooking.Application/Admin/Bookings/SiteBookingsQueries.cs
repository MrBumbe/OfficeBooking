using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Application.Policies;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Admin.Bookings;

/// <summary>
/// Read side of the site bookings list (T17n, ADR-049): every booking of a site – also those made for colleagues and
/// guests – for its Power Users, Site Managers, Site Admins and Global Admins. The site comes from the database and is checked with
/// <see cref="AccessScopeExtensions.CanManageBookings"/>; changes go through <see cref="IBookingService"/>. A Group Manager
/// of the site (T27) sees only the bookings of their team members and the guests they host.
/// </summary>
public interface ISiteBookingsQueries
{
    /// <summary>One page of the site's bookings matching <paramref name="filter"/>.</summary>
    Task<AdminResult<SiteBookingsList>> GetBookingsAsync(SiteBookingsFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// A booking on a site the user manages, for moving it (owner's name in <see cref="MyBookingItem.OwnerName"/>), or
    /// <c>null</c> when it does not exist or its site is not managed by the user.
    /// </summary>
    Task<MyBookingDetails?> GetManagedBookingAsync(Guid bookingId, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISiteBookingsQueries"/>
public sealed partial class SiteBookingsQueries(
    IAppDbContext db,
    IAccessScope scope,
    ICurrentActor actor,
    IBookingPolicyResolver policies,
    ISiteHolidays holidays,
    IClock clock,
    ILogger<SiteBookingsQueries> logger) : ISiteBookingsQueries
{
    public const int PageSize = 25;

    /// <summary>Default range: today and the next 7 days.</summary>
    public const int DefaultDays = 7;

    /// <summary>Longest range one list may cover (the To date is moved in).</summary>
    public const int MaxDays = 366;

    public async Task<AdminResult<SiteBookingsList>> GetBookingsAsync(SiteBookingsFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var site = await db.Sites.AsNoTracking()
            .Where(s => s.Id == filter.SiteId)
            .Select(s => new { s.Id, s.Name, s.TimeZoneId })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (site is null)
        {
            return AdminResult<SiteBookingsList>.From(AdminResult.NotFound());
        }

        var teamOnly = !scope.CanManageBookings(site.Id);
        if (teamOnly && !scope.IsGroupManager(site.Id))
        {
            using var _ = logger.BeginOperation("Admin", "ViewSiteBookings", site.Id);
            LogForbidden("ViewSiteBookings", site.Id);
            return AdminResult<SiteBookingsList>.From(AdminResult.Forbidden());
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(site.TimeZoneId);
        var now = clock.UtcNow;
        var today = SiteReach.DayOf(now, zone);
        var from = filter.From ?? today;
        var to = filter.To ?? from.AddDays(DefaultDays);
        if (to < from)
        {
            (from, to) = (to, from);
        }

        if (to.DayNumber - from.DayNumber >= MaxDays)
        {
            to = from.AddDays(MaxDays - 1);
        }

        var fromUtc = Occupancy.DayUtc(from, zone).StartUtc;
        var toUtc = Occupancy.DayUtc(to, zone).EndUtc;

        var floors = await (
                from f in db.Floors.AsNoTracking()
                join b in db.Buildings on f.BuildingId equals b.Id
                where b.SiteId == site.Id
                orderby b.SortOrder, b.Name, f.SortOrder, f.Name
                select new SiteFloorOption(f.Id, f.Name, b.Name, f.IsActive && b.IsActive))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var floorId = filter.FloorId is { } wanted && floors.Any(f => f.Id == wanted) ? wanted : (Guid?)null;

        var query =
            from b in db.Bookings
            join d in db.Desks on b.DeskId equals d.Id
            join a in db.Areas on d.AreaId equals a.Id
            join f in db.Floors on a.FloorId equals f.Id
            join bu in db.Buildings on f.BuildingId equals bu.Id
            join u in db.Users on b.UserId equals u.Id
            where d.SiteId == site.Id && b.StartUtc < toUtc && fromUtc < b.EndUtc
            select new Row
            {
                Booking = b,
                DeskCode = d.Code,
                DeskName = d.Name,
                AreaName = a.Name,
                FloorId = f.Id,
                FloorName = f.Name,
                BuildingName = bu.Name,
                UserName = u.DisplayName,
                UserIsActive = u.IsActive,
                NormalizedUsername = u.NormalizedDomainUsername,
            };

        if (floorId is { } floor)
        {
            query = query.Where(r => r.FloorId == floor);
        }

        if (teamOnly)
        {
            // Group Manager (T27): team members' bookings (incl. guests they host) and the guests the manager hosts.
            List<Guid> team = [.. scope.TeamMemberIds[site.Id]];
            var me = actor.UserId ?? Guid.Empty;
            query = query.Where(r => team.Contains(r.Booking.UserId) || (r.Booking.UserId == me && r.Booking.GuestName != null));
        }

        query = filter.Status switch
        {
            SiteBookingStatusFilter.Active => query.Where(r => r.Booking.Status == BookingStatus.Active),
            SiteBookingStatusFilter.Cancelled => query.Where(r => r.Booking.Status == BookingStatus.Cancelled),
            _ => query,
        };

        var holidayNames = await holidays.GetAsync(site.Id, from, to, cancellationToken).ConfigureAwait(false);
        if (filter.HolidayOnly)
        {
            query = query
                .Where(r => r.Booking.Status == BookingStatus.Active && !r.Booking.HolidayConfirmed && r.Booking.EndUtc > now)
                .Where(HolidayDayFilter.StartsWithin<Row>(
                    r => r.Booking.StartUtc, holidayNames.Keys.Select(date => Occupancy.DayUtc(date, zone))));
        }

        string? userName = null;
        if (filter.UserId is { } userId)
        {
            query = query.Where(r => r.Booking.UserId == userId);
            // Name only for a person the caller may see here (PT-007): someone with a booking on this site, and for a
            // Group Manager a team member (or the manager). Any other id shows no name.
            var mayShowName = !teamOnly || scope.IsTeamMember(site.Id, userId) || userId == actor.UserId;
            userName = mayShowName
                ? await db.Users.AsNoTracking()
                    .Where(u => u.Id == userId
                                && db.Bookings.Any(b => b.UserId == u.Id && db.Desks.Any(d => d.Id == b.DeskId && d.SiteId == site.Id)))
                    .Select(u => u.DisplayName)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false)
                : null;
        }

        var search = filter.Search?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            var upper = search.ToUpperInvariant();
            var lower = search.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // ToLower() is translated to SQL (LOWER) – culture overloads are not.
            query = query.Where(r => r.NormalizedUsername.Contains(upper)
                                     || r.UserName.ToLower().Contains(lower)
                                     || (r.Booking.GuestName != null && r.Booking.GuestName.ToLower().Contains(lower))
                                     || (r.Booking.GuestCompany != null && r.Booking.GuestCompany.ToLower().Contains(lower)));
#pragma warning restore CA1304, CA1311, CA1862
        }
        else
        {
            search = null;
        }

        var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var pageCount = Math.Max(1, (total + PageSize - 1) / PageSize);
        var page = Math.Clamp(filter.Page, 1, pageCount);

        // Tracked on purpose: the row version is a shadow property only available through the change tracker.
        var rows = await query
            .OrderBy(r => r.Booking.StartUtc).ThenBy(r => r.DeskCode).ThenBy(r => r.Booking.Id)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var actors = await ActorNamesAsync(rows, cancellationToken).ConfigureAwait(false);
        var items = rows.Select(r => ToItem(r, zone, now, actors, holidayNames)).ToList();
        return AdminResult<SiteBookingsList>.Ok(new SiteBookingsList(
            site.Id, site.Name, site.TimeZoneId, today, from, to, floorId, filter.Status, search, filter.UserId, userName,
            floors, items, total, page, PageSize) { TeamOnly = teamOnly, HolidayOnly = filter.HolidayOnly });
    }

    public async Task<MyBookingDetails?> GetManagedBookingAsync(Guid bookingId, CancellationToken cancellationToken = default)
    {
        var row = await (
                from b in db.Bookings
                join d in db.Desks on b.DeskId equals d.Id
                join a in db.Areas on d.AreaId equals a.Id
                join f in db.Floors on a.FloorId equals f.Id
                join bu in db.Buildings on f.BuildingId equals bu.Id
                join s in db.Sites on d.SiteId equals s.Id
                join u in db.Users on b.UserId equals u.Id
                where b.Id == bookingId
                select new
                {
                    Booking = b,
                    d.Code,
                    d.Name,
                    AreaName = a.Name,
                    FloorId = f.Id,
                    FloorName = f.Name,
                    BuildingName = bu.Name,
                    SiteId = s.Id,
                    SiteName = s.Name,
                    s.TimeZoneId,
                    OwnerName = u.DisplayName,
                })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (row is null || !scope.CanManageBookingsOf(row.SiteId, row.Booking.UserId))
        {
            return null;
        }

        var booking = row.Booking;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(row.TimeZoneId);
        var now = clock.UtcNow;
        var state = StateOf(booking, now);
        var item = new MyBookingItem(
            booking.Id,
            booking.DeskId,
            row.Code,
            row.Name,
            row.AreaName,
            row.FloorId,
            row.FloorName,
            row.BuildingName,
            row.SiteId,
            row.SiteName,
            row.TimeZoneId,
            TimeZoneInfo.ConvertTime(booking.StartUtc, zone).DateTime,
            TimeZoneInfo.ConvertTime(booking.EndUtc, zone).DateTime,
            state,
            booking.CancelledAt is { } cancelled ? TimeZoneInfo.ConvertTime(cancelled, zone).DateTime : null,
            booking.CancelledByUserId is { } by && by != booking.UserId,
            RowVersions.Get(db.Bookings.Entry(booking)),
            state is MyBookingState.Upcoming or MyBookingState.InProgress, // managers are not bound by the cutoff
            null)
        {
            GuestName = booking.GuestName,
            GuestCompany = booking.GuestCompany,
            OwnerName = row.OwnerName,
        };

        var policy = (await policies.GetEffectivePolicyAsync(row.SiteId, cancellationToken).ConfigureAwait(false)).Policy;
        return new MyBookingDetails(item, MyBookingsQueries.CurrentRequest(policy, item.StartLocal, item.EndLocal));
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    /// <summary>Display names of the users who made or cancelled the bookings (stamped as <c>DOMAIN\name</c> / user id).</summary>
    private async Task<ActorNames> ActorNamesAsync(List<Row> rows, CancellationToken cancellationToken)
    {
        var usernames = rows
            .Select(r => r.Booking.CreatedBy)
            .OfType<string>()
            .Select(User.NormalizeUsername)
            .Distinct()
            .ToList();
        var byUsername = usernames.Count == 0
            ? new Dictionary<string, string>()
            : await db.Users.AsNoTracking()
                .Where(u => usernames.Contains(u.NormalizedDomainUsername))
                .ToDictionaryAsync(u => u.NormalizedDomainUsername, u => u.DisplayName, cancellationToken)
                .ConfigureAwait(false);

        var cancellerIds = rows.Select(r => r.Booking.CancelledByUserId).OfType<Guid>().Distinct().ToList();
        var byId = cancellerIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users.AsNoTracking()
                .Where(u => cancellerIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken)
                .ConfigureAwait(false);
        return new ActorNames(byUsername, byId);
    }

    private SiteBookingItem ToItem(
        Row r, TimeZoneInfo zone, DateTimeOffset now, ActorNames actors, IReadOnlyDictionary<DateOnly, string> holidayNames)
    {
        var b = r.Booking;
        var state = StateOf(b, now);
        var changeable = state is MyBookingState.Upcoming or MyBookingState.InProgress;
        var holidayName = holidayNames.GetValueOrDefault(SiteReach.DayOf(b.StartUtc, zone));
        var bookedBy = b.CreatedBy is null ? null
            : actors.ByUsername.TryGetValue(User.NormalizeUsername(b.CreatedBy), out var name) ? name
            : b.CreatedBy;
        var cancelledBy = b.CancelledByUserId is { } by ? actors.ById.GetValueOrDefault(by) : null;
        return new SiteBookingItem(
            b.Id,
            b.DeskId,
            r.DeskCode,
            r.DeskName,
            r.AreaName,
            r.FloorId,
            r.FloorName,
            r.BuildingName,
            TimeZoneInfo.ConvertTime(b.StartUtc, zone).DateTime,
            TimeZoneInfo.ConvertTime(b.EndUtc, zone).DateTime,
            state,
            b.UserId,
            r.UserName,
            r.UserIsActive,
            b.GuestName,
            b.GuestCompany,
            bookedBy,
            b.CancelledAt is { } cancelled ? TimeZoneInfo.ConvertTime(cancelled, zone).DateTime : null,
            cancelledBy,
            RowVersions.Get(db.Bookings.Entry(b)),
            changeable)
        {
            HolidayName = holidayName,
            HolidayUnconfirmed = holidayName is not null && changeable && !b.HolidayConfirmed,
        };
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

    private sealed record ActorNames(Dictionary<string, string> ByUsername, Dictionary<Guid, string> ById);

    /// <summary>Query row (a class with settable members so EF Core can translate filters on it).</summary>
    private sealed class Row
    {
        public required Booking Booking { get; init; }

        public required string DeskCode { get; init; }

        public string? DeskName { get; init; }

        public required string AreaName { get; init; }

        public Guid FloorId { get; init; }

        public required string FloorName { get; init; }

        public required string BuildingName { get; init; }

        public required string UserName { get; init; }

        public bool UserIsActive { get; init; }

        public required string NormalizedUsername { get; init; }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid targetSiteId);
}
