using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Application.Policies;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Bookings;

/// <summary>
/// Read side of desk booking (T15, ADR-034): where a user can book and which desks of a floor are free for a slot.
/// Open to every signed-in user. Who booked a desk is included only when <see cref="BookedByVisibility"/> allows it
/// (site privacy setting, T17).
/// </summary>
public interface IDeskAvailabilityQueries
{
    /// <summary>Active sites, buildings and floors that contain at least one active desk in an active area.</summary>
    Task<BookingLocations> GetLocationsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Desk statuses of <paramref name="floorId"/> for the slot in <paramref name="selection"/> (defaults from the site
    /// policy fill the gaps), or <c>null</c> when the floor does not exist or it or a location above it is inactive.
    /// </summary>
    Task<FloorAvailability?> GetFloorAvailabilityAsync(Guid floorId, BookingSelection selection, CancellationToken cancellationToken = default);

    /// <summary>
    /// Multi-day picker (T17p): the status of one desk on each bookable day for the slot of <paramref name="selection"/>
    /// (its date is only the default pick). <c>null</c> when the desk does not exist, is not active/bookable or its site is
    /// not reachable for the user.
    /// </summary>
    Task<DeskDays?> GetDeskDaysAsync(Guid deskId, BookingSelection selection, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IDeskAvailabilityQueries"/>
public sealed class DeskAvailabilityQueries(
    IAppDbContext db,
    ICurrentActor actor,
    IAccessScope scope,
    IBookingPolicyResolver policies,
    ISiteHolidays siteHolidays,
    IClock clock) : IDeskAvailabilityQueries
{
    /// <summary>Order in which a default slot is picked from the allowed ones.</summary>
    private static readonly BookingSlot[] SlotOrder = [BookingSlot.FullDay, BookingSlot.Morning, BookingSlot.Afternoon, BookingSlot.Custom];

    public async Task<BookingLocations> GetLocationsAsync(CancellationToken cancellationToken = default)
    {
        var rows = await (
                from f in db.Floors.AsNoTracking()
                join b in db.Buildings on f.BuildingId equals b.Id
                join s in db.Sites on b.SiteId equals s.Id
                where f.IsActive && b.IsActive && s.IsActive
                      && db.Areas.Any(a => a.FloorId == f.Id && a.IsActive
                                           && db.Desks.Any(d => d.AreaId == a.Id && d.IsActive && d.ResourceType == ResourceType.Desk))
                select new
                {
                    SiteId = s.Id,
                    SiteName = s.Name,
                    s.TimeZoneId,
                    BuildingId = b.Id,
                    BuildingName = b.Name,
                    BuildingSort = b.SortOrder,
                    FloorId = f.Id,
                    FloorName = f.Name,
                    FloorSort = f.SortOrder,
                })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Only sites the user reaches (closed by default, ADR-046).
        var now = clock.UtcNow;
        var sites = rows
            .Where(r => SiteReach.CanReach(scope, r.SiteId, r.TimeZoneId, now))
            .GroupBy(r => (r.SiteId, r.SiteName, r.TimeZoneId))
            .OrderBy(g => g.Key.SiteName, StringComparer.OrdinalIgnoreCase)
            .Select(site => new SiteOption(
                site.Key.SiteId,
                site.Key.SiteName,
                site.Key.TimeZoneId,
                [.. site.GroupBy(r => (r.BuildingId, r.BuildingName, r.BuildingSort))
                    .OrderBy(g => g.Key.BuildingSort)
                    .ThenBy(g => g.Key.BuildingName, StringComparer.OrdinalIgnoreCase)
                    .Select(building => new BuildingOption(
                        building.Key.BuildingId,
                        building.Key.BuildingName,
                        [.. building.OrderBy(r => r.FloorSort)
                            .ThenBy(r => r.FloorName, StringComparer.OrdinalIgnoreCase)
                            .Select(r => new FloorOption(r.FloorId, r.FloorName))]))]))
            .ToList();

        return new BookingLocations(sites);
    }

    public async Task<FloorAvailability?> GetFloorAvailabilityAsync(
        Guid floorId, BookingSelection selection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);

        var floor = await (
                from f in db.Floors.AsNoTracking()
                join b in db.Buildings on f.BuildingId equals b.Id
                join s in db.Sites on b.SiteId equals s.Id
                where f.Id == floorId && f.IsActive && b.IsActive && s.IsActive
                select new
                {
                    SiteId = s.Id,
                    SiteName = s.Name,
                    s.TimeZoneId,
                    BuildingId = b.Id,
                    BuildingName = b.Name,
                    FloorName = f.Name,
                    s.ShowBookedBy,
                })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var now = clock.UtcNow;
        if (floor is null || !SiteReach.CanReach(scope, floor.SiteId, floor.TimeZoneId, now))
        {
            return null; // unknown, inactive or not reachable for this user (hidden like a missing floor)
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(floor.TimeZoneId);
        var policy = (await policies.GetEffectivePolicyAsync(floor.SiteId, cancellationToken).ConfigureAwait(false)).Policy;
        var options = LimitToAccess(OptionsFor(policy, TimeZoneInfo.ConvertTime(now, zone).DateTime), floor.SiteId);
        var request = Normalize(selection, policy, options, TimeZoneInfo.ConvertTime(now, zone).DateTime);

        // Holidays and closure days (T33): the shown date warns, the day arrows mark the ones around it.
        var holidayFrom = request.Date < options.Today ? request.Date : options.Today;
        var holidayTo = request.Date > options.LastDate ? request.Date : options.LastDate;
        var holidays = await siteHolidays.GetAsync(floor.SiteId, holidayFrom, holidayTo, cancellationToken).ConfigureAwait(false);
        FloorAvailability WithHolidays(FloorAvailability result) =>
            result with { Holiday = holidays.GetValueOrDefault(request.Date), Holidays = holidays };

        var userId = actor.UserId;

        // The booking being moved: one's own, or – for a manager of its site (T17n) – someone else's. Quota and overlap
        // are then checked for the booking's owner ("subject"), as BookingService does; any other id is not ignored.
        var moving = selection.IgnoreBookingId is { } ignoredId && userId is { } actorId
            ? await (
                    from b in db.Bookings.AsNoTracking()
                    join d in db.Desks on b.DeskId equals d.Id
                    where b.Id == ignoredId
                    select new { b.Id, b.UserId, IsGuest = b.GuestName != null, d.SiteId })
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false) is { } found && (found.UserId == actorId || scope.CanManageBookingsOf(found.SiteId, found.UserId))
                ? found
                : null
            : null;
        var ignore = moving?.Id;
        var subjectId = moving?.UserId ?? userId;

        // Moving a guest booking (ADR-048): the host's quota and own bookings do not matter.
        var movingGuest = moving is { IsGuest: true };
        var activeOnSite = subjectId is { } id && !movingGuest
            ? await db.Bookings.AsNoTracking()
                .Where(b => b.UserId == id && b.GuestName == null && b.Status == BookingStatus.Active && b.EndUtc > now)
                .Where(b => ignore == null || b.Id != ignore)
                .Where(b => db.Desks.Any(d => d.Id == b.DeskId && d.SiteId == floor.SiteId))
                .CountAsync(cancellationToken)
                .ConfigureAwait(false)
            : 0;

        var evaluation = policy.Evaluate(request, zone, now, activeOnSite);
        var violations = evaluation.Violations;
        if (evaluation.StartUtc is { } requestedStart
            && SiteReach.AccessEndedViolation(scope, floor.SiteId, SiteReach.DayOf(requestedStart, zone)) is { } accessEnded)
        {
            violations = [.. violations, accessEnded];
        }

        var desks = await LoadDesksAsync(floorId, cancellationToken).ConfigureAwait(false);

        if (evaluation.StartUtc is not { } startUtc || evaluation.EndUtc is not { } endUtc)
        {
            // Times cannot be resolved (e.g. inside a DST gap): show the desks without a status claim.
            return WithHolidays(Build(floor.SiteId, floor.SiteName, floor.TimeZoneId, floor.BuildingId, floor.BuildingName, floorId, floor.FloorName,
                options, request, null, null, violations, Group(desks, _ => DeskStatus.Unavailable), null));
        }

        var showNames = BookedByVisibility.CanSeeNames(scope, floor.SiteId, floor.ShowBookedBy);
        var rows = await (
                from b in db.Bookings.AsNoTracking()
                join d in db.Desks on b.DeskId equals d.Id
                join a in db.Areas on d.AreaId equals a.Id
                join u in db.Users on b.UserId equals u.Id
                where a.FloorId == floorId && b.Status == BookingStatus.Active && b.StartUtc < endUtc && startUtc < b.EndUtc
                      && (ignore == null || b.Id != ignore) // the booking being moved does not block its desk
                orderby b.StartUtc
                select new { b.DeskId, b.UserId, u.DisplayName, b.GuestName, b.GuestCompany })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // A guest booking is not "yours" (the desk is taken by the guest); its host always sees the guest's name.
        var taken = rows
            .Select(t => new
            {
                t.DeskId,
                IsMine = t.UserId == userId && t.GuestName == null,
                Name = BookedByVisibility.CanSeeName(scope, floor.SiteId, floor.ShowBookedBy, t.UserId)
                       || (t.GuestName != null && t.UserId == userId)
                    ? BookedByVisibility.Label(t.DisplayName, t.GuestName, t.GuestCompany, BookedByVisibility.ShowsHost(scope, floor.SiteId, t.UserId))
                    : null,
            })
            .ToList();
        var mine = taken.Where(t => t.IsMine).Select(t => t.DeskId).ToHashSet();
        var bookedBy = taken
            .GroupBy(t => t.DeskId)
            .ToDictionary(g => g.Key, g => g.Any(t => t.Name != null)
                ? string.Join(", ", g.Where(t => t.Name != null).Select(t => t.Name).Distinct())
                : null);

        var own = subjectId is { } ownerId && !movingGuest
            ? await FindOwnOverlapAsync(ownerId, startUtc, endUtc, ignore, cancellationToken).ConfigureAwait(false)
            : null;

        var areas = Group(
            desks,
            d => mine.Contains(d.Id) ? DeskStatus.Mine
                : bookedBy.ContainsKey(d.Id) ? DeskStatus.Booked
                : d.IsBookable ? DeskStatus.Free
                : DeskStatus.Unavailable,
            d => !mine.Contains(d.Id) && bookedBy.TryGetValue(d.Id, out var name) ? name : null);

        return WithHolidays(Build(floor.SiteId, floor.SiteName, floor.TimeZoneId, floor.BuildingId, floor.BuildingName, floorId, floor.FloorName,
            options, request, TimeZoneInfo.ConvertTime(startUtc, zone).DateTime, TimeZoneInfo.ConvertTime(endUtc, zone).DateTime,
            violations, areas, own) with { ShowsBookedBy = showNames, CanManage = scope.CanBookForOthers(floor.SiteId) });
    }

    /// <summary>Most days the multi-day picker offers (T17p), however far ahead the policy allows booking.</summary>
    public const int MaxPickerDays = 56;

    public async Task<DeskDays?> GetDeskDaysAsync(Guid deskId, BookingSelection selection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);

        var desk = await (
                from d in db.Desks.AsNoTracking()
                join a in db.Areas on d.AreaId equals a.Id
                join f in db.Floors on a.FloorId equals f.Id
                join b in db.Buildings on f.BuildingId equals b.Id
                join s in db.Sites on d.SiteId equals s.Id
                where d.Id == deskId && d.ResourceType == ResourceType.Desk
                      && d.IsActive && d.IsBookable && a.IsActive && f.IsActive && b.IsActive && s.IsActive
                select new { d.Id, d.Code, d.SiteId, s.TimeZoneId })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var now = clock.UtcNow;
        if (desk is null || !SiteReach.CanReach(scope, desk.SiteId, desk.TimeZoneId, now))
        {
            return null;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(desk.TimeZoneId);
        var nowLocal = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var policy = (await policies.GetEffectivePolicyAsync(desk.SiteId, cancellationToken).ConfigureAwait(false)).Policy;
        var options = LimitToAccess(OptionsFor(policy, nowLocal), desk.SiteId);
        var request = Normalize(selection, policy, options, nowLocal);

        // Each day with the same slot; the quota is left out here (it depends on how many days are picked – the booking
        // reports it), every other policy rule closes the day.
        var last = options.LastDate < options.Today.AddDays(MaxPickerDays - 1) ? options.LastDate : options.Today.AddDays(MaxPickerDays - 1);
        var holidays = await siteHolidays.GetAsync(desk.SiteId, options.Today, last, cancellationToken).ConfigureAwait(false);
        var days = new List<(DateOnly Date, DateTimeOffset? Start, DateTimeOffset? End, string? Closed)>();
        for (var date = options.Today; date <= last; date = date.AddDays(1))
        {
            if (!options.AllowWeekends && date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            var evaluation = policy.Evaluate(request with { Date = date }, zone, now, 0);
            var violations = evaluation.Violations.Where(v => v.Code != PolicyViolationCode.TooManyActiveBookings).ToList();
            if (SiteReach.AccessEndedViolation(scope, desk.SiteId, date) is { } accessEnded)
            {
                violations.Add(accessEnded);
            }

            days.Add(violations.Count > 0 || evaluation.StartUtc is null || evaluation.EndUtc is null
                ? (date, null, null, violations.Count > 0 ? violations[0].Message : "This time cannot be booked on this day.")
                : (date, evaluation.StartUtc, evaluation.EndUtc, null));
        }

        var open = days.Where(d => d.Start is not null).ToList();
        if (open.Count == 0)
        {
            return new DeskDays(desk.Id, desk.Code, request,
                [.. days.Select(d => new DeskDay(d.Date, DeskDayStatus.Closed, d.Closed, Holiday: holidays.GetValueOrDefault(d.Date)))]);
        }

        var rangeStart = open.Min(d => d.Start!.Value);
        var rangeEnd = open.Max(d => d.End!.Value);
        var userId = actor.UserId;
        var deskBookings = await db.Bookings.AsNoTracking()
            .Where(b => b.DeskId == desk.Id && b.Status == BookingStatus.Active && b.StartUtc < rangeEnd && rangeStart < b.EndUtc)
            .Select(b => new { b.StartUtc, b.EndUtc, Mine = b.UserId == userId && b.GuestName == null })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var ownBookings = userId is { } ownerId
            ? await (
                    from b in db.Bookings.AsNoTracking()
                    join d in db.Desks on b.DeskId equals d.Id
                    where b.UserId == ownerId && b.GuestName == null && b.Status == BookingStatus.Active
                          && b.DeskId != desk.Id && b.StartUtc < rangeEnd && rangeStart < b.EndUtc
                    select new { b.StartUtc, b.EndUtc, d.Code })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false)
            : [];

        var result = days.Select(day =>
        {
            if (day.Start is not { } start || day.End is not { } end)
            {
                return new DeskDay(day.Date, DeskDayStatus.Closed, day.Closed, Holiday: holidays.GetValueOrDefault(day.Date));
            }

            var taken = deskBookings.Where(b => b.StartUtc < end && start < b.EndUtc).ToList();
            var status = taken.Count == 0 ? DeskDayStatus.Free
                : taken.Any(b => b.Mine) ? DeskDayStatus.Mine
                : DeskDayStatus.Booked;
            var own = ownBookings.FirstOrDefault(b => b.StartUtc < end && start < b.EndUtc)?.Code;
            return new DeskDay(day.Date, status, OwnDeskCode: own, Holiday: holidays.GetValueOrDefault(day.Date));
        });
        return new DeskDays(desk.Id, desk.Code, request, [.. result]);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    /// <summary>
    /// A grant with a last day (T17k) shortens the bookable window for this user – managers and Group Managers (who reach
    /// the site through their role) are not limited.
    /// </summary>
    private BookingOptions LimitToAccess(BookingOptions options, Guid siteId) =>
        !scope.CanBookForOthers(siteId)
        && scope.BookingSites.TryGetValue(siteId, out var lastDay) && lastDay is { } accessEnds
        && accessEnds < options.LastDate
            ? options with { LastDate = accessEnds < options.Today ? options.Today : accessEnds }
            : options;

    private static FloorAvailability Build(
        Guid siteId, string siteName, string timeZoneId, Guid buildingId, string buildingName, Guid floorId, string floorName,
        BookingOptions options, BookingRequest request, DateTime? startLocal, DateTime? endLocal,
        IReadOnlyList<PolicyViolation> violations, IReadOnlyList<AreaAvailability> areas, OwnBookingInfo? own) =>
        new(siteId, siteName, timeZoneId, buildingId, buildingName, floorId, floorName, options, request, startLocal, endLocal,
            violations, areas, own);

    private async Task<List<DeskRow>> LoadDesksAsync(Guid floorId, CancellationToken cancellationToken)
    {
        var desks = await (
                from d in db.Desks.AsNoTracking()
                join a in db.Areas on d.AreaId equals a.Id
                where a.FloorId == floorId && a.IsActive && d.IsActive && d.ResourceType == ResourceType.Desk
                orderby a.SortOrder, a.Name, d.Code
                select new DeskRow(a.Id, a.Name, d.Id, d.Code, d.Name, d.IsBookable, d.Note))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Active equipment tags of the floor's desks (T17f), in the site's display order.
        var equipment = (await (
                    from e in db.DeskEquipment.AsNoTracking()
                    join t in db.EquipmentTags on e.EquipmentTagId equals t.Id
                    join d in db.Desks on e.DeskId equals d.Id
                    join a in db.Areas on d.AreaId equals a.Id
                    where a.FloorId == floorId && t.IsActive
                    orderby t.SortOrder, t.Name
                    select new { e.DeskId, t.Name })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .GroupBy(r => r.DeskId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(r => r.Name)]);
        return [.. desks.Select(d => equipment.TryGetValue(d.Id, out var names) ? d with { Equipment = names } : d)];
    }

    private static List<AreaAvailability> Group(List<DeskRow> desks, Func<DeskRow, DeskStatus> status, Func<DeskRow, string?>? bookedBy = null) =>
        [.. desks
            .GroupBy(d => (d.AreaId, d.AreaName))
            .Select(g => new AreaAvailability(g.Key.AreaId, g.Key.AreaName,
                [.. g.Select(d => new DeskAvailability(d.Id, d.Code, d.Name, status(d), bookedBy?.Invoke(d))
                {
                    Equipment = d.Equipment,
                    Note = d.Note,
                })]))];

    private async Task<OwnBookingInfo?> FindOwnOverlapAsync(
        Guid userId, DateTimeOffset startUtc, DateTimeOffset endUtc, Guid? ignore, CancellationToken cancellationToken)
    {
        var row = await (
                from b in db.Bookings.AsNoTracking()
                join d in db.Desks on b.DeskId equals d.Id
                join a in db.Areas on d.AreaId equals a.Id
                join f in db.Floors on a.FloorId equals f.Id
                join s in db.Sites on d.SiteId equals s.Id
                where b.UserId == userId && b.GuestName == null && b.Status == BookingStatus.Active
                      && b.StartUtc < endUtc && startUtc < b.EndUtc
                      && (ignore == null || b.Id != ignore)
                orderby b.StartUtc
                select new { b.Id, d.Code, SiteName = s.Name, FloorName = f.Name, s.TimeZoneId, b.StartUtc, b.EndUtc })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(row.TimeZoneId);
        return new OwnBookingInfo(
            row.Id, row.Code, row.SiteName, row.FloorName,
            TimeZoneInfo.ConvertTime(row.StartUtc, zone).DateTime, TimeZoneInfo.ConvertTime(row.EndUtc, zone).DateTime);
    }

    /// <summary>Form options of a site's policy; <paramref name="nowLocal"/> is the current site local time.</summary>
    public static BookingOptions OptionsFor(BookingPolicy policy, DateTime nowLocal)
    {
        var today = DateOnly.FromDateTime(nowLocal);
        return new BookingOptions(
            [.. SlotOrder.Where(policy.IsSlotAllowed)],
            today,
            today.AddDays(policy.MaxDaysAhead),
            policy.WorkdayStart,
            policy.WorkdayEnd,
            policy.HalfDaySplit,
            policy.AllowWeekends,
            policy.MaxDuration);
    }

    /// <summary>
    /// Fills the gaps of a selection: a slot the policy does not allow becomes the first allowed one, a missing date the
    /// first bookable day (today unless the workday is over or it is a blocked weekend day), missing custom times the
    /// workday (capped at the maximum duration). Dates far outside the bookable range fall back to that default too.
    /// </summary>
    public static BookingRequest Normalize(BookingSelection selection, BookingPolicy policy, BookingOptions options, DateTime nowLocal)
    {
        var slot = selection.Slot is { } chosen && policy.IsSlotAllowed(chosen) ? chosen : options.Slots[0];
        var date = selection.Date is { } picked && picked >= options.Today.AddYears(-1) && picked <= options.LastDate.AddYears(1)
            ? picked
            : DefaultDate(options, nowLocal);

        if (slot != BookingSlot.Custom)
        {
            return new BookingRequest(slot, date);
        }

        var start = selection.Start ?? options.WorkdayStart;
        var end = selection.End ?? DefaultEnd(start, options);
        return BookingRequest.Custom(date, start, end);
    }

    private static TimeOnly DefaultEnd(TimeOnly start, BookingOptions options)
    {
        if (start >= options.WorkdayEnd)
        {
            return options.WorkdayEnd;
        }

        var untilEnd = options.WorkdayEnd - start;
        return options.MaxDuration is { } max && max < untilEnd ? start.Add(max) : options.WorkdayEnd;
    }

    private static DateOnly DefaultDate(BookingOptions options, DateTime nowLocal)
    {
        var date = options.Today;
        if (TimeOnly.FromDateTime(nowLocal) >= options.WorkdayEnd)
        {
            date = date.AddDays(1);
        }

        while (!options.AllowWeekends && date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            date = date.AddDays(1);
        }

        return date <= options.LastDate ? date : options.Today;
    }

    private sealed record DeskRow(Guid AreaId, string AreaName, Guid Id, string Code, string? Name, bool IsBookable, string? Note)
    {
        public IReadOnlyList<string> Equipment { get; init; } = [];
    }
}
