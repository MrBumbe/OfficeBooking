namespace OfficeBooking.Application.Admin.Attendance;

/// <summary>Attendance filter (T28). <c>TeamId</c> <c>null</c> = everyone the viewer may see on the site.</summary>
/// <remarks>
/// <para><c>From</c>/<c>To</c>: Site-local dates (inclusive). Missing → <see cref="AttendanceQueries.DefaultMonths"/> whole
/// months up to the end of the current month; swapped when reversed; shortened to <see cref="AttendanceQueries.MaxDays"/> days.</para>
/// </remarks>
public sealed record AttendanceFilter(Guid SiteId, DateOnly? From = null, DateOnly? To = null, Guid? TeamId = null);

/// <summary>A site the viewer may see attendance for, and whether for the whole site or their own teams only.</summary>
public sealed record AttendanceSite(Guid Id, string Name, bool IsActive, bool SiteWide);

/// <summary>How many of the open days a person booked.</summary>
public enum AttendanceLevel
{
    /// <summary>At least <see cref="AttendanceQueries.FewPercent"/> % of the open days (or no open days at all).</summary>
    Normal = 0,

    /// <summary>Some, but fewer than <see cref="AttendanceQueries.FewPercent"/> % of the open days.</summary>
    Few = 1,

    /// <summary>No booked day in the period.</summary>
    None = 2,
}

/// <summary>
/// Attendance on one site for a period (T28, ADR-053, ADR-054): booked days – days with an own, not cancelled booking
/// starting on a site-local day the site's booking policy keeps open – per person, per team and per month.
/// </summary>
/// <remarks>
/// <para><c>SiteWide</c>: The viewer sees the whole site (Site Manager, Site Admin, Global Admin); otherwise only the
/// Group Manager's own teams.</para>
/// <para><c>TeamId</c>/<c>TeamName</c>: The team the report is filtered to.</para>
/// <para><c>Today</c>: Today on the site; days after it count the bookings made so far.</para>
/// <para><c>OpenDays</c>: Open days in the period (policy: weekends only when allowed).</para>
/// <para><c>FutureOpenDays</c>: Part of <c>OpenDays</c> after today.</para>
/// <para><c>Months</c>: Calendar months of the period (clipped to it), in order – the columns of the per-person table.</para>
/// <para><c>Teams</c>: Teams the viewer may see on the site (all teams, or the Group Manager's own), with their figures.</para>
/// <para><c>People</c>: Site-wide without a team: everyone with a booked day plus every team member (each once);
/// otherwise the members of the selected team or of the Group Manager's teams. Ordered by name.</para>
/// <para><c>Total</c>: The figures over <c>People</c> – a person in several teams counts once.</para>
/// <para><c>UnresolvedGroups</c>: AD groups of the shown teams whose members could not be resolved.</para>
/// </remarks>
public sealed record AttendanceReport(
    Guid SiteId,
    string SiteName,
    bool SiteWide,
    Guid? TeamId,
    string? TeamName,
    DateOnly From,
    DateOnly To,
    DateOnly Today,
    int OpenDays,
    int FutureOpenDays,
    IReadOnlyList<AttendanceMonth> Months,
    IReadOnlyList<AttendanceGroup> Teams,
    IReadOnlyList<AttendancePerson> People,
    AttendanceGroup Total,
    IReadOnlyList<string> UnresolvedGroups)
{
    /// <summary>Number of days in the period.</summary>
    public int DayCount => To.DayNumber - From.DayNumber + 1;

    /// <summary>People with few or no booked days (<see cref="AttendanceLevel.Few"/>/<see cref="AttendanceLevel.None"/>), fewest first.</summary>
    public IReadOnlyList<AttendancePerson> LowAttendance =>
        [.. People.Where(p => p.Level != AttendanceLevel.Normal).OrderBy(p => p.Days).ThenBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
}

/// <summary>A calendar month of the period (clipped to it).</summary>
public sealed record AttendanceMonth(int Year, int Month, DateOnly From, DateOnly To, int OpenDays)
{
    /// <summary>The first day of the month (for labels).</summary>
    public DateOnly Start => new(Year, Month, 1);

    /// <summary>Whether the period covers only part of the month.</summary>
    public bool IsPartial => From.Day != 1 || To != Start.AddMonths(1).AddDays(-1);
}

/// <summary>A person's booked days (AD display name only).</summary>
/// <remarks>
/// <para><c>Teams</c>: Names of every team on the site the person is in – several teams get the "member of n teams" marker.</para>
/// <para><c>DaysPerMonth</c>: Booked days per <see cref="AttendanceReport.Months"/> entry.</para>
/// <para><c>Percent</c>: <c>Days</c> of the period's open days, in whole percent.</para>
/// </remarks>
public sealed record AttendancePerson(
    Guid UserId,
    string DisplayName,
    bool IsActive,
    IReadOnlyList<string> Teams,
    IReadOnlyList<int> DaysPerMonth,
    int Days,
    int Percent,
    AttendanceLevel Level);

/// <summary>Figures of a group of people – a team or all shown people.</summary>
/// <remarks>
/// <para><c>Id</c>/<c>Name</c>/<c>ManagerName</c>: The team; <c>null</c> for the total.</para>
/// <para><c>AverageDays</c>: Booked days per person, one decimal.</para>
/// <para><c>Percent</c>: All booked days / (people × open days), in whole percent.</para>
/// <para><c>MonthPercents</c>: The same per month (<c>null</c> for a month without open days) – the trend.</para>
/// <para><c>Few</c>/<c>None</c>: People with few / no booked days.</para>
/// </remarks>
public sealed record AttendanceGroup(
    Guid? Id,
    string? Name,
    string? ManagerName,
    int People,
    int Days,
    double AverageDays,
    int Percent,
    IReadOnlyList<int?> MonthPercents,
    int Few,
    int None);
