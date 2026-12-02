using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Admin.Dashboard;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Application.Policies;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Application.Admin.Attendance;

/// <summary>
/// Attendance statistics (T28, ADR-053, ADR-054): booked days per person, team and month on one site. Site Managers,
/// Site Admins and Global Admins see the whole site (<see cref="AccessScopeExtensions.CanSeeSiteAttendance"/>); a Group
/// Manager sees the members of their own teams only. Power Users see the dashboard, not attendance per person.
/// </summary>
public interface IAttendanceQueries
{
    /// <summary>Sites the user may see attendance for (site picker), ordered by name.</summary>
    Task<IReadOnlyList<AttendanceSite>> ListSitesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The report for <paramref name="filter"/>; NotFound for an unknown site or team (or a team of another site),
    /// Forbidden for a site – or a team – outside the user's reach.
    /// </summary>
    Task<AdminResult<AttendanceReport>> GetReportAsync(AttendanceFilter filter, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IAttendanceQueries"/>
/// <remarks>
/// Loads a narrow projection of the period's own bookings on the site and counts site-local days in memory (DST-correct,
/// portable). Team members are resolved through <see cref="ITeamMembership"/> on every call (AD group members included).
/// </remarks>
public sealed partial class AttendanceQueries(
    IAppDbContext db,
    IAccessScope scope,
    ICurrentActor actor,
    ITeamMembership teams,
    ISiteHolidays holidays,
    IClock clock,
    ILogger<AttendanceQueries> logger) : IAttendanceQueries
{
    /// <summary>Default period: this month and the two before it (whole months).</summary>
    public const int DefaultMonths = 3;

    /// <summary>Longest period one report may cover (the To date is moved in) – a year plus a day, like the dashboard.</summary>
    public const int MaxDays = DashboardQueries.MaxDays;

    /// <summary>Below this share of the open days a person has "few" booked days (roughly less than one day a week).</summary>
    public const int FewPercent = 20;

    public async Task<IReadOnlyList<AttendanceSite>> ListSitesAsync(CancellationToken cancellationToken = default)
    {
        List<Guid> teamSites = [.. scope.TeamMemberIds.Keys];
        var siteWide = db.Sites.AsNoTracking().WhereTeamsManageable(scope, s => s.Id).Select(s => s.Id);
        var sites = await db.Sites.AsNoTracking()
            .Where(s => siteWide.Contains(s.Id) || teamSites.Contains(s.Id))
            .OrderBy(s => s.Name)
            .Select(s => new { s.Id, s.Name, s.IsActive })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. sites.Select(s => new AttendanceSite(s.Id, s.Name, s.IsActive, scope.CanSeeSiteAttendance(s.Id)))];
    }

    public async Task<AdminResult<AttendanceReport>> GetReportAsync(AttendanceFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var site = await db.Sites.AsNoTracking()
            .Where(s => s.Id == filter.SiteId)
            .Select(s => new { s.Id, s.Name, s.TimeZoneId })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (site is null)
        {
            return AdminResult<AttendanceReport>.From(AdminResult.NotFound());
        }

        using var _ = logger.BeginOperation("Admin", "ViewAttendance", site.Id);
        var siteWide = scope.CanSeeSiteAttendance(site.Id);
        if (!siteWide && !(scope.IsGroupManager(site.Id) && actor.UserId is not null))
        {
            LogForbidden(site.Id);
            return AdminResult<AttendanceReport>.From(AdminResult.Forbidden());
        }

        // Teams: every team of the site (marker names), the viewer's teams (all for site-wide viewers).
        var siteTeams = await teams.GetSiteTeamsAsync(site.Id, cancellationToken).ConfigureAwait(false);
        var visibleTeams = siteWide ? siteTeams : [.. siteTeams.Where(t => t.ManagerUserId == actor.UserId)];
        ResolvedTeam? selected = null;
        if (filter.TeamId is { } teamId)
        {
            selected = visibleTeams.FirstOrDefault(t => t.Id == teamId);
            if (selected is null)
            {
                if (siteTeams.Any(t => t.Id == teamId))
                {
                    LogTeamForbidden(teamId, site.Id);
                    return AdminResult<AttendanceReport>.From(AdminResult.Forbidden());
                }

                return AdminResult<AttendanceReport>.From(AdminResult.NotFound());
            }
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(site.TimeZoneId);
        var today = SiteReach.DayOf(clock.UtcNow, zone);
        var (from, to) = ResolvePeriod(filter.From, filter.To, today);
        var dayCount = to.DayNumber - from.DayNumber + 1;
        var calendar = await LoadCalendarAsync(site.Id, zone, from, dayCount, cancellationToken).ConfigureAwait(false);
        var booked = await LoadBookedDaysAsync(site.Id, calendar, cancellationToken).ConfigureAwait(false);

        // Who is shown: the selected team, the Group Manager's teams, or (site-wide) everyone who booked plus all team members.
        var people = new HashSet<Guid>();
        if (selected is not null)
        {
            people.UnionWith(selected.MemberUserIds);
        }
        else
        {
            foreach (var team in visibleTeams)
            {
                people.UnionWith(team.MemberUserIds);
            }

            if (siteWide)
            {
                people.UnionWith(booked.Keys);
            }
        }

        var months = Months(from, to, calendar);
        var users = await LoadUsersAsync(people, cancellationToken).ConfigureAwait(false);
        var teamNames = siteTeams
            .SelectMany(t => t.MemberUserIds.Select(id => (UserId: id, t.DisplayName)))
            .GroupBy(x => x.UserId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(x => x.DisplayName).Order(StringComparer.CurrentCultureIgnoreCase)]);

        var persons = people
            .Where(users.ContainsKey)
            .Select(id => Person(id, users[id], teamNames.GetValueOrDefault(id) ?? [], booked.GetValueOrDefault(id), months, calendar.OpenDays))
            .OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.UserId)
            .ToList();
        var byId = persons.ToDictionary(p => p.UserId);

        var teamRows = visibleTeams
            .OrderBy(t => t.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => Group(t.Id, t.DisplayName, t.ManagerName,
                [.. t.MemberUserIds.Where(byId.ContainsKey).Select(id => byId[id])], months, calendar.OpenDays))
            .ToList();
        var total = Group(null, null, null, persons, months, calendar.OpenDays);
        var unresolved = (selected is null ? visibleTeams : [selected])
            .SelectMany(t => t.UnresolvedGroups)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var futureOpen = Enumerable.Range(0, dayCount).Count(i => calendar.Open[i] && from.AddDays(i) > today);
        return AdminResult<AttendanceReport>.Ok(new AttendanceReport(
            site.Id, site.Name, siteWide, selected?.Id, selected?.DisplayName, from, to, today,
            calendar.OpenDays, futureOpen, months, teamRows, persons, total, unresolved));
    }

    /// <summary>
    /// The period: defaults to <see cref="DefaultMonths"/> whole months ending with the current month, swapped when
    /// reversed, at most <see cref="MaxDays"/> long; absurd dates fall back to the default.
    /// </summary>
    public static (DateOnly From, DateOnly To) ResolvePeriod(DateOnly? from, DateOnly? to, DateOnly today)
    {
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var defaultFrom = monthStart.AddMonths(-(DefaultMonths - 1));
        var defaultTo = monthStart.AddMonths(1).AddDays(-1);
        if (from is null && to is null)
        {
            return (defaultFrom, defaultTo);
        }

        var start = from ?? new DateOnly(to!.Value.Year, to.Value.Month, 1);
        var end = to ?? new DateOnly(start.Year, start.Month, 1).AddMonths(1).AddDays(-1);
        if (end < start)
        {
            (start, end) = (end, start);
        }

        var min = today.AddYears(-OccupancyQueries.MaxYearsFromToday);
        var max = today.AddYears(OccupancyQueries.MaxYearsFromToday);
        if (start < min || start > max || end < min || end > max)
        {
            return (defaultFrom, defaultTo);
        }

        if (end.DayNumber - start.DayNumber >= MaxDays)
        {
            end = start.AddDays(MaxDays - 1);
        }

        return (start, end);
    }

    /// <summary>Whether <paramref name="days"/> of <paramref name="openDays"/> is none, few or normal.</summary>
    public static AttendanceLevel LevelOf(int days, int openDays) =>
        openDays <= 0 ? AttendanceLevel.Normal
        : days == 0 ? AttendanceLevel.None
        : days * 100 < FewPercent * openDays ? AttendanceLevel.Few
        : AttendanceLevel.Normal;

    private static AttendancePerson Person(
        Guid id, UserRow user, IReadOnlyList<string> teamNames, HashSet<int>? days, List<AttendanceMonth> months, int openDays)
    {
        var perMonth = new int[months.Count];
        if (days is not null)
        {
            foreach (var day in days)
            {
                perMonth[MonthIndex(months, day)]++;
            }
        }

        var count = days?.Count ?? 0;
        return new AttendancePerson(id, user.DisplayName, user.IsActive, teamNames, perMonth, count,
            Occupancy.Percent(count, openDays), LevelOf(count, openDays));
    }

    private static AttendanceGroup Group(
        Guid? id, string? name, string? managerName, List<AttendancePerson> members, List<AttendanceMonth> months, int openDays)
    {
        var n = members.Count;
        var days = members.Sum(p => p.Days);
        var monthPercents = months.Select((m, i) => m.OpenDays == 0 || n == 0
            ? (int?)null
            : Occupancy.Percent(members.Sum(p => p.DaysPerMonth[i]), n * m.OpenDays)).ToList();
        return new AttendanceGroup(
            id, name, managerName, n, days,
            n == 0 ? 0 : Math.Round((double)days / n, 1, MidpointRounding.AwayFromZero),
            Occupancy.Percent(days, n * openDays),
            monthPercents,
            members.Count(p => p.Level == AttendanceLevel.Few),
            members.Count(p => p.Level == AttendanceLevel.None));
    }

    private static int MonthIndex(List<AttendanceMonth> months, int dayIndex)
    {
        var date = months[0].From.AddDays(dayIndex);
        return months.FindIndex(m => m.From <= date && date <= m.To);
    }

    private static List<AttendanceMonth> Months(DateOnly from, DateOnly to, Calendar calendar)
    {
        var months = new List<AttendanceMonth>();
        for (var start = new DateOnly(from.Year, from.Month, 1); start <= to; start = start.AddMonths(1))
        {
            var mFrom = start < from ? from : start;
            var mEnd = start.AddMonths(1).AddDays(-1);
            var mTo = mEnd > to ? to : mEnd;
            var open = 0;
            for (var d = mFrom; d <= mTo; d = d.AddDays(1))
            {
                if (calendar.Open[d.DayNumber - from.DayNumber])
                {
                    open++;
                }
            }

            months.Add(new AttendanceMonth(start.Year, start.Month, mFrom, mTo, open));
        }

        return months;
    }

    private async Task<Calendar> LoadCalendarAsync(Guid siteId, TimeZoneInfo zone, DateOnly from, int dayCount, CancellationToken cancellationToken)
    {
        var policies = await db.BookingPolicies.AsNoTracking()
            .Where(p => p.SiteId == null || p.SiteId == siteId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var policy = EffectivePolicy.Choose(policies.FirstOrDefault(p => p.SiteId == siteId), policies.FirstOrDefault(p => p.SiteId == null)).Policy;

        // Public holidays and closure days count as closed days (T33, ADR-063).
        var closed = await holidays.GetAsync(siteId, from, from.AddDays(dayCount - 1), cancellationToken).ConfigureAwait(false);

        var starts = new DateTimeOffset[dayCount + 1];
        var open = new bool[dayCount];
        for (var i = 0; i < dayCount; i++)
        {
            var date = from.AddDays(i);
            starts[i] = Occupancy.DayUtc(date, zone).StartUtc;
            open[i] = (policy.AllowWeekends || date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                      && !closed.ContainsKey(date);
        }

        starts[dayCount] = Occupancy.DayUtc(from.AddDays(dayCount - 1), zone).EndUtc;
        return new Calendar(starts, open);
    }

    /// <summary>Per user: the indexes of the open days with an own, not cancelled booking starting that day.</summary>
    private async Task<Dictionary<Guid, HashSet<int>>> LoadBookedDaysAsync(Guid siteId, Calendar calendar, CancellationToken cancellationToken)
    {
        var start = calendar.Starts[0];
        var end = calendar.Starts[^1];
        var rows = await (
                from b in db.Bookings.AsNoTracking()
                join d in db.Desks on b.DeskId equals d.Id
                where d.SiteId == siteId && b.Status != BookingStatus.Cancelled && b.GuestName == null
                      && b.StartUtc >= start && b.StartUtc < end
                select new { b.UserId, b.StartUtc })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var result = new Dictionary<Guid, HashSet<int>>();
        foreach (var row in rows)
        {
            var day = calendar.DayOf(row.StartUtc);
            if (day < 0 || !calendar.Open[day])
            {
                continue;
            }

            if (!result.TryGetValue(row.UserId, out var days))
            {
                days = result[row.UserId] = [];
            }

            days.Add(day);
        }

        return result;
    }

    private async Task<Dictionary<Guid, UserRow>> LoadUsersAsync(HashSet<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var list = ids.ToList();
        return await db.Users.AsNoTracking()
            .Where(u => list.Contains(u.Id))
            .Select(u => new UserRow(u.Id, u.DisplayName, u.IsActive))
            .ToDictionaryAsync(u => u.Id, cancellationToken)
            .ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action ViewAttendance denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(Guid targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action ViewAttendance denied for team {TeamId} on site {TargetSiteId}: not the user's team")]
    private partial void LogTeamForbidden(Guid teamId, Guid targetSiteId);

    private sealed record UserRow(Guid Id, string DisplayName, bool IsActive);

    /// <summary>The period in UTC: <c>Starts[i]</c> = start of day i, <c>Starts[^1]</c> = end of the last day.</summary>
    private sealed record Calendar(DateTimeOffset[] Starts, bool[] Open)
    {
        public int OpenDays { get; } = Open.Count(o => o);

        /// <summary>Index of the day containing <paramref name="instant"/>, or -1 outside the period.</summary>
        public int DayOf(DateTimeOffset instant)
        {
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

            return lo < Open.Length && Starts[lo] <= instant ? lo : -1;
        }
    }
}
