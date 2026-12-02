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
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Admin.Dashboard;

/// <summary>
/// Admin dashboard (T21, ADR-052): bookings, occupancy, most used desks, most active users and utilization per site or
/// floor for a period. Open to Power Users, Site Managers, Site Admins and Global Admins for the sites they manage
/// (<see cref="AccessScopeExtensions.CanManageBookings"/>); the site comes from the database, not the form.
/// </summary>
public interface IDashboardQueries
{
    /// <summary>The report for <paramref name="filter"/>; NotFound for an unknown site, Forbidden for one outside the scope.</summary>
    Task<AdminResult<DashboardReport>> GetReportAsync(DashboardFilter filter, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IDashboardQueries"/>
/// <remarks>
/// Loads the period's bookings of the covered sites as a narrow projection and aggregates in memory: day boundaries are
/// site-local (DST-correct via <see cref="Occupancy.DayUtc"/>), which differs between sites and is not portable SQL.
/// </remarks>
public sealed partial class DashboardQueries(
    IAppDbContext db,
    IAccessScope scope,
    ISiteHolidays holidays,
    IClock clock,
    ILogger<DashboardQueries> logger) : IDashboardQueries
{
    /// <summary>Default period: the last 30 days up to and including today.</summary>
    public const int DefaultDays = 30;

    /// <summary>Longest period one report may cover (the To date is moved in).</summary>
    public const int MaxDays = 366;

    /// <summary>Length of the "most used desks" and "most active users" lists.</summary>
    public const int TopCount = 10;

    public async Task<AdminResult<DashboardReport>> GetReportAsync(DashboardFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        List<SiteRow> sites;
        if (filter.SiteId is { } siteId)
        {
            var site = await db.Sites.AsNoTracking()
                .Where(s => s.Id == siteId)
                .Select(s => new SiteRow(s.Id, s.Name, s.TimeZoneId, s.IsActive))
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (site is null)
            {
                return AdminResult<DashboardReport>.From(AdminResult.NotFound());
            }

            if (!scope.CanManageBookings(site.Id))
            {
                using var _ = logger.BeginOperation("Admin", "ViewDashboard", site.Id);
                LogForbidden("ViewDashboard", site.Id);
                return AdminResult<DashboardReport>.From(AdminResult.Forbidden());
            }

            sites = [site];
        }
        else
        {
            sites = await db.Sites.AsNoTracking()
                .WhereBookingsManageable(scope, s => s.Id)
                .Where(s => s.IsActive)
                .OrderBy(s => s.Name)
                .Select(s => new SiteRow(s.Id, s.Name, s.TimeZoneId, s.IsActive))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        // The period's dates: the selected site's "today", for all sites the first site's (UTC without sites).
        var defaultZone = sites.Count > 0 ? TimeZoneInfo.FindSystemTimeZoneById(sites[0].TimeZoneId) : TimeZoneInfo.Utc;
        var today = SiteReach.DayOf(clock.UtcNow, defaultZone);
        var (from, to) = ResolvePeriod(filter.From, filter.To, today);
        var dayCount = to.DayNumber - from.DayNumber + 1;

        var siteIds = sites.Select(s => s.Id).ToList();
        var calendars = await LoadCalendarsAsync(sites, from, dayCount, cancellationToken).ConfigureAwait(false);
        var desks = await LoadDesksAsync(siteIds, cancellationToken).ConfigureAwait(false);
        var bookings = await LoadBookingsAsync(siteIds, calendars.Values, cancellationToken).ConfigureAwait(false);

        var tally = Tally(bookings, calendars, dayCount);
        var bySite = filter.SiteId is null;

        // Occupancy per site (summary, chart) and per utilization row (site or floor).
        var siteOccupancy = Aggregate(desks.Values.Where(d => d.Counted), d => d.SiteId, tally, calendars, dayCount);
        var days = Enumerable.Range(0, dayCount).Select(i =>
        {
            var open = siteOccupancy.Values.Where(o => o.Open[i]).ToList();
            var counted = open.Count > 0 ? open : [.. siteOccupancy.Values];
            return new DashboardDay(from.AddDays(i), tally.BookingsPerDay[i],
                counted.Sum(o => o.Occupied[i]), counted.Sum(o => o.Capacity[i]), open.Count > 0);
        }).ToList();
        var openDays = days.Where(d => d.IsOpen && d.Capacity > 0).ToList();
        var average = Occupancy.Percent(openDays.Sum(d => d.Occupied), openDays.Sum(d => d.Capacity));
        var peak = openDays.OrderByDescending(d => d.Percent).ThenBy(d => d.Date).FirstOrDefault();

        var bookingsPerSite = tally.Desks
            .GroupBy(kv => desks[kv.Key].SiteId)
            .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value.Bookings));
        var utilization = bySite
            ? sites.Select(s => Utilization(s.Id, s.Name, s.IsActive, siteOccupancy.GetValueOrDefault(s.Id), bookingsPerSite.GetValueOrDefault(s.Id))).ToList()
            : FloorUtilization(desks, tally, calendars, dayCount);

        var topDesks = tally.Desks
            .Select(kv => (Desk: desks[kv.Key], Stats: kv.Value))
            .OrderByDescending(x => x.Stats.Days.Count).ThenByDescending(x => x.Stats.Bookings)
            .ThenBy(x => x.Desk.Code, StringComparer.OrdinalIgnoreCase)
            .Take(TopCount)
            .Select(x => new DashboardDesk(x.Desk.Id, x.Desk.Code, x.Desk.Name,
                bySite ? $"{sites.First(s => s.Id == x.Desk.SiteId).Name} · {x.Desk.BuildingName} · {x.Desk.FloorName}"
                       : $"{x.Desk.BuildingName} · {x.Desk.FloorName}",
                x.Stats.Days.Count, x.Stats.Bookings))
            .ToList();

        // Names only for viewers who may see attendance per person on every covered site (ADR-055: Power Users see
        // site-wide figures only, no names in statistics).
        var usersVisible = sites.TrueForAll(s => scope.CanSeeSiteAttendance(s.Id));
        var topUserStats = (usersVisible ? tally.Users : [])
            .OrderByDescending(kv => kv.Value.Bookings).ThenByDescending(kv => kv.Value.Days.Count)
            .Take(TopCount * 2) // ties are broken by name below
            .ToList();
        var topUserIds = topUserStats.Select(kv => kv.Key).ToList();
        var names = await db.Users.AsNoTracking()
            .Where(u => topUserIds.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName })
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken)
            .ConfigureAwait(false);
        var topUsers = topUserStats
            .Select(kv => new DashboardUser(kv.Key, names.GetValueOrDefault(kv.Key) ?? "?", kv.Value.Bookings, kv.Value.Days.Count))
            .OrderByDescending(u => u.Bookings).ThenByDescending(u => u.DaysBooked)
            .ThenBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Take(TopCount)
            .ToList();

        return AdminResult<DashboardReport>.Ok(new DashboardReport(
            filter.SiteId, filter.SiteId is null ? null : sites[0].Name, sites.Count, from, to, today,
            tally.Bookings, tally.Cancelled, tally.Guests, tally.Users.Count, average, peak,
            days, topDesks, topUsers, utilization)
        {
            UsersVisible = usersVisible,
        });
    }

    /// <summary>The period: defaults to the last <see cref="DefaultDays"/> days, swapped when reversed, at most <see cref="MaxDays"/> long.</summary>
    public static (DateOnly From, DateOnly To) ResolvePeriod(DateOnly? from, DateOnly? to, DateOnly today)
    {
        var end = to ?? (from is { } f ? f.AddDays(DefaultDays - 1) : today);
        var start = from ?? end.AddDays(-(DefaultDays - 1));
        if (end < start)
        {
            (start, end) = (end, start);
        }

        // Guard against absurd values (same bound as the occupancy view).
        var min = today.AddYears(-OccupancyQueries.MaxYearsFromToday);
        var max = today.AddYears(OccupancyQueries.MaxYearsFromToday);
        if (start < min || start > max || end < min || end > max)
        {
            (start, end) = (today.AddDays(-(DefaultDays - 1)), today);
        }

        if (end.DayNumber - start.DayNumber >= MaxDays)
        {
            end = start.AddDays(MaxDays - 1);
        }

        return (start, end);
    }

    private async Task<Dictionary<Guid, SiteCalendar>> LoadCalendarsAsync(
        List<SiteRow> sites, DateOnly from, int dayCount, CancellationToken cancellationToken)
    {
        var siteIds = sites.Select(s => s.Id).ToList();
        var policies = await db.BookingPolicies.AsNoTracking()
            .Where(p => p.SiteId == null || siteIds.Contains(p.SiteId.Value))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var global = policies.FirstOrDefault(p => p.SiteId == null);

        // Public holidays and closure days count as closed days (T33, ADR-063).
        var closed = await holidays.GetForSitesAsync(siteIds, from, from.AddDays(dayCount - 1), cancellationToken).ConfigureAwait(false);

        return sites.ToDictionary(s => s.Id, s =>
        {
            var siteHolidays = closed.GetValueOrDefault(s.Id);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(s.TimeZoneId);
            var policy = EffectivePolicy.Choose(policies.FirstOrDefault(p => p.SiteId == s.Id), global).Policy;
            var starts = new DateTimeOffset[dayCount + 1];
            var open = new bool[dayCount];
            for (var i = 0; i < dayCount; i++)
            {
                var date = from.AddDays(i);
                starts[i] = Occupancy.DayUtc(date, zone).StartUtc;
                open[i] = (policy.AllowWeekends || date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                          && siteHolidays?.ContainsKey(date) != true;
            }

            starts[dayCount] = Occupancy.DayUtc(from.AddDays(dayCount - 1), zone).EndUtc;
            return new SiteCalendar(starts, open);
        });
    }

    private async Task<Dictionary<Guid, DeskRow>> LoadDesksAsync(List<Guid> siteIds, CancellationToken cancellationToken) =>
        await (
                from d in db.Desks.AsNoTracking()
                join a in db.Areas on d.AreaId equals a.Id
                join f in db.Floors on a.FloorId equals f.Id
                join b in db.Buildings on f.BuildingId equals b.Id
                where siteIds.Contains(d.SiteId)
                select new DeskRow(
                    d.Id, d.SiteId, d.Code, d.Name, d.IsBookable,
                    d.IsActive && d.ResourceType == ResourceType.Desk && a.IsActive && f.IsActive && b.IsActive,
                    f.Id, f.Name, f.SortOrder, f.IsActive && b.IsActive, b.Name, b.SortOrder))
            .ToDictionaryAsync(d => d.Id, cancellationToken)
            .ConfigureAwait(false);

    private async Task<List<BookingRow>> LoadBookingsAsync(
        List<Guid> siteIds, IEnumerable<SiteCalendar> calendars, CancellationToken cancellationToken)
    {
        var list = calendars.ToList();
        if (list.Count == 0)
        {
            return [];
        }

        // One window covering every site's period (time zones differ); each booking is placed in its own site's days.
        var windowStart = list.Min(c => c.Starts[0]);
        var windowEnd = list.Max(c => c.Starts[^1]);
        return await (
                from b in db.Bookings.AsNoTracking()
                join d in db.Desks on b.DeskId equals d.Id
                where siteIds.Contains(d.SiteId) && b.StartUtc < windowEnd && windowStart < b.EndUtc
                select new BookingRow(b.DeskId, d.SiteId, b.UserId, b.GuestName != null, b.StartUtc, b.EndUtc, b.Status == BookingStatus.Cancelled))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static Tallies Tally(List<BookingRow> bookings, Dictionary<Guid, SiteCalendar> calendars, int dayCount)
    {
        var tally = new Tallies(dayCount);
        foreach (var b in bookings)
        {
            var calendar = calendars[b.SiteId];
            var startDay = calendar.DayOf(b.StartUtc);
            if (b.Cancelled)
            {
                if (startDay >= 0)
                {
                    tally.Cancelled++;
                }

                continue;
            }

            var desk = tally.Desks.TryGetValue(b.DeskId, out var d) ? d : tally.Desks[b.DeskId] = new DeskStats();
            if (startDay >= 0)
            {
                tally.Bookings++;
                tally.BookingsPerDay[startDay]++;
                desk.Bookings++;
                if (b.IsGuest)
                {
                    tally.Guests++;
                }
                else
                {
                    var user = tally.Users.TryGetValue(b.UserId, out var u) ? u : tally.Users[b.UserId] = new UserStats();
                    user.Bookings++;
                    user.Days.Add(startDay);
                }
            }

            // Every day the booking overlaps counts the desk as occupied (once per desk and day).
            for (var i = calendar.FirstDayEndingAfter(b.StartUtc); i < dayCount && calendar.Starts[i] < b.EndUtc; i++)
            {
                desk.Days.Add(i);
            }
        }

        foreach (var (deskId, stats) in tally.Desks.Where(kv => kv.Value.Bookings == 0 && kv.Value.Days.Count == 0).ToList())
        {
            tally.Desks.Remove(deskId); // only bookings outside the period's days (other time zones' window edge)
        }

        return tally;
    }

    /// <summary>Occupancy per day for each group of counted desks (site or floor), ADR-036 rules.</summary>
    private static Dictionary<Guid, GroupOccupancy> Aggregate(
        IEnumerable<DeskRow> countedDesks, Func<DeskRow, Guid> key, Tallies tally, Dictionary<Guid, SiteCalendar> calendars, int dayCount)
    {
        var result = new Dictionary<Guid, GroupOccupancy>();
        foreach (var desk in countedDesks)
        {
            var k = key(desk);
            if (!result.TryGetValue(k, out var group))
            {
                group = result[k] = new GroupOccupancy(dayCount, calendars[desk.SiteId].Open);
            }

            var used = tally.Desks.GetValueOrDefault(desk.Id)?.Days;
            if (desk.IsBookable)
            {
                group.Desks++;
            }

            for (var i = 0; i < dayCount; i++)
            {
                var occupied = used?.Contains(i) == true;
                if (desk.IsBookable || occupied)
                {
                    group.Capacity[i]++;
                }

                if (occupied)
                {
                    group.Occupied[i]++;
                }
            }
        }

        return result;
    }

    private static DashboardUtilization Utilization(Guid id, string name, bool isActive, GroupOccupancy? occupancy, int bookings)
    {
        var open = occupancy is null ? [] : Enumerable.Range(0, occupancy.Open.Length).Where(i => occupancy.Open[i] && occupancy.Capacity[i] > 0).ToList();
        var average = occupancy is null ? 0 : Occupancy.Percent(open.Sum(i => occupancy.Occupied[i]), open.Sum(i => occupancy.Capacity[i]));
        var peak = occupancy is null || open.Count == 0 ? 0 : open.Max(i => Occupancy.Percent(occupancy.Occupied[i], occupancy.Capacity[i]));
        return new DashboardUtilization(id, name, isActive, occupancy?.Desks ?? 0, bookings, average, peak);
    }

    private static List<DashboardUtilization> FloorUtilization(
        Dictionary<Guid, DeskRow> desks, Tallies tally, Dictionary<Guid, SiteCalendar> calendars, int dayCount)
    {
        var occupancy = Aggregate(desks.Values.Where(d => d.Counted), d => d.FloorId, tally, calendars, dayCount);
        var bookingsPerFloor = tally.Desks
            .GroupBy(kv => desks[kv.Key].FloorId)
            .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value.Bookings));

        return desks.Values
            .Where(d => occupancy.ContainsKey(d.FloorId) || bookingsPerFloor.GetValueOrDefault(d.FloorId) > 0)
            .GroupBy(d => d.FloorId)
            .Select(g => g.First())
            .OrderBy(d => d.BuildingSort).ThenBy(d => d.BuildingName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.FloorSort).ThenBy(d => d.FloorName, StringComparer.OrdinalIgnoreCase)
            .Select(d => Utilization(d.FloorId, $"{d.BuildingName} · {d.FloorName}", d.FloorActive,
                occupancy.GetValueOrDefault(d.FloorId), bookingsPerFloor.GetValueOrDefault(d.FloorId)))
            .ToList();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid targetSiteId);

    private sealed record SiteRow(Guid Id, string Name, string TimeZoneId, bool IsActive);

    private sealed record DeskRow(
        Guid Id, Guid SiteId, string Code, string? Name, bool IsBookable, bool Counted,
        Guid FloorId, string FloorName, int FloorSort, bool FloorActive, string BuildingName, int BuildingSort);

    private sealed record BookingRow(Guid DeskId, Guid SiteId, Guid UserId, bool IsGuest, DateTimeOffset StartUtc, DateTimeOffset EndUtc, bool Cancelled);

    /// <summary>A site's period in UTC: <c>Starts[i]</c> = start of day i, <c>Starts[^1]</c> = end of the last day.</summary>
    private sealed record SiteCalendar(DateTimeOffset[] Starts, bool[] Open)
    {
        /// <summary>Index of the day containing <paramref name="instant"/>, or -1 outside the period.</summary>
        public int DayOf(DateTimeOffset instant)
        {
            var i = FirstDayEndingAfter(instant);
            return i >= 0 && i < Open.Length && Starts[i] <= instant ? i : -1;
        }

        /// <summary>The first day whose end lies after <paramref name="instant"/> (0 before the period, day count after it).</summary>
        public int FirstDayEndingAfter(DateTimeOffset instant)
        {
            // Binary search over the day ends Starts[1..].
            int lo = 0, hi = Open.Length;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (Starts[mid + 1] > instant)
                {
                    hi = mid;
                }
                else
                {
                    lo = mid + 1;
                }
            }

            return lo;
        }
    }

    private sealed class Tallies(int dayCount)
    {
        public int Bookings { get; set; }

        public int Cancelled { get; set; }

        public int Guests { get; set; }

        public int[] BookingsPerDay { get; } = new int[dayCount];

        public Dictionary<Guid, DeskStats> Desks { get; } = [];

        public Dictionary<Guid, UserStats> Users { get; } = [];
    }

    private sealed class DeskStats
    {
        public int Bookings { get; set; }

        public HashSet<int> Days { get; } = [];
    }

    private sealed class UserStats
    {
        public int Bookings { get; set; }

        public HashSet<int> Days { get; } = [];
    }

    private sealed class GroupOccupancy(int dayCount, bool[] open)
    {
        public int Desks { get; set; }

        public int[] Capacity { get; } = new int[dayCount];

        public int[] Occupied { get; } = new int[dayCount];

        public bool[] Open { get; } = open;
    }
}
