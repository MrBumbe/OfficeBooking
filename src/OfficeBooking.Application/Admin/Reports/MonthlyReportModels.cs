using OfficeBooking.Application.Admin.Attendance;
using OfficeBooking.Application.Admin.Dashboard;

namespace OfficeBooking.Application.Admin.Reports;

/// <summary>
/// CSV files of the monthly report (T29, ADR-055). The whole report is a printable page (<c>ViewAsync</c>) – the browser
/// saves it as PDF; there is no server-side PDF.
/// </summary>
public enum ReportFormat
{
    /// <summary>Attendance per person as CSV (Site Manager, Site Admin, Global Admin; Group Manager for their teams).</summary>
    AttendanceCsv = 1,

    /// <summary>Overview per day as CSV (Power User and up).</summary>
    OverviewCsv = 2,
}

/// <summary>A site the viewer may export a monthly report for, and which parts the report holds.</summary>
/// <remarks>
/// <para><c>Overview</c>: The dashboard figures (Power User and up, like the dashboard page).</para>
/// <para><c>Attendance</c>: Attendance per person; <c>AttendanceSiteWide</c> = the whole site, otherwise the Group
/// Manager's own teams.</para>
/// <para>The report names people only in the attendance part (and the most active users, which need the same rights) –
/// a site with <c>Attendance</c> <c>false</c> gives figures without names (Power User).</para>
/// </remarks>
public sealed record ReportSite(Guid Id, string Name, bool IsActive, bool Overview, bool Attendance, bool AttendanceSiteWide);

/// <summary>Which month of which site, in which format. <c>Year</c>/<c>Month</c> = a calendar month on the site.</summary>
public sealed record MonthlyReportRequest(Guid SiteId, int Year, int Month, ReportFormat Format);

/// <summary>
/// The monthly report of one site (T29, ADR-055): the dashboard figures (<see cref="Overview"/>) and/or attendance
/// (<see cref="Attendance"/>) of one calendar month – each part only when the viewer may see it on the pages.
/// </summary>
/// <remarks>
/// <para><c>Month</c>: The first day of the month; <c>From</c>/<c>To</c> = the whole month (site-local).</para>
/// <para><c>Today</c>: Today on the site – a month that is not over yet counts the bookings made so far.</para>
/// <para><c>GeneratedAt</c>: When the report was made, in the site's time zone.</para>
/// <para><c>GeneratedBy</c>: <c>DOMAIN\name</c> of the viewer (or <c>system</c>).</para>
/// <para><c>Usernames</c>: <c>DOMAIN\name</c> per user id of the people in the report (owner decision: name + username).</para>
/// </remarks>
public sealed record MonthlyReport(
    Guid SiteId,
    string SiteName,
    DateOnly Month,
    DateOnly From,
    DateOnly To,
    DateOnly Today,
    DateTimeOffset GeneratedAt,
    string GeneratedBy,
    DashboardReport? Overview,
    AttendanceReport? Attendance,
    IReadOnlyDictionary<Guid, string> Usernames)
{
    /// <summary>The month is not over yet on the site (it includes today or later days).</summary>
    public bool IsIncomplete => To >= Today;

    /// <summary>The report names people (attendance per person or the most active users).</summary>
    public bool ContainsPersonalData =>
        (Attendance?.People.Count ?? 0) > 0 || (Overview?.TopUsers.Count ?? 0) > 0;

    /// <summary><c>DOMAIN\name</c> of a user in the report, or an empty string.</summary>
    public string UsernameOf(Guid userId) => Usernames.TryGetValue(userId, out var name) ? name : string.Empty;
}

/// <summary>A rendered CSV file, ready for a download.</summary>
public sealed record ReportFile(string FileName, string ContentType, byte[] Content);
