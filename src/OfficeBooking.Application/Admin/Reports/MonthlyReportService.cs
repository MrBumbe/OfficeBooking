using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Admin.Attendance;
using OfficeBooking.Application.Admin.Audit;
using OfficeBooking.Application.Admin.Dashboard;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Application.Admin.Reports;

/// <summary>
/// Monthly report (T29, ADR-055): one calendar month of one site as a printable page (the browser saves it as PDF) or as
/// CSV. The report follows the rights of the pages it summarises – the dashboard figures for Power Users and up
/// (<see cref="AccessScopeExtensions.CanManageBookings"/>, names only with attendance rights), the attendance part for
/// Site Managers, Site Admins and Global Admins (whole site) and Group Managers (own teams). Every view and download is
/// written to the audit log.
/// </summary>
/// <remarks>
/// The scheduled e-mail (T30) sends a <em>link</em> to the report page, never the data: the recipient signs in, the rights
/// are checked when the link is opened, and opening it is audited as a view.
/// </remarks>
public interface IMonthlyReportService
{
    /// <summary>Sites the user may export a report for, with the parts it would hold, ordered by name.</summary>
    Task<IReadOnlyList<ReportSite>> ListSitesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The report of a month: NotFound for an unknown site, Forbidden for a site without any part for the user, Invalid
    /// for a month that does not exist or is more than five years away.
    /// </summary>
    Task<AdminResult<MonthlyReport>> BuildAsync(Guid siteId, int year, int month, CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="BuildAsync"/> for the report page, plus an audit entry (<see cref="AuditActions.ReportViewed"/>) – opening
    /// the page counts as a download.
    /// </summary>
    Task<AdminResult<MonthlyReport>> ViewAsync(Guid siteId, int year, int month, CancellationToken cancellationToken = default);

    /// <summary>
    /// Builds the report as a CSV file and writes an audit entry (<see cref="AuditActions.ReportExported"/>).
    /// Forbidden also when the format needs a part the user may not see (attendance CSV for a Power User, overview CSV
    /// for a Group Manager without a site role).
    /// </summary>
    Task<AdminResult<ReportFile>> ExportAsync(MonthlyReportRequest request, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IMonthlyReportService"/>
public sealed partial class MonthlyReportService(
    IAppDbContext db,
    IAccessScope scope,
    ICurrentActor actor,
    IDashboardQueries dashboard,
    IAttendanceQueries attendance,
    ICorrelationContext correlation,
    IClock clock,
    ILogger<MonthlyReportService> logger) : IMonthlyReportService
{
    public Task<IReadOnlyList<ReportSite>> ListSitesAsync(CancellationToken cancellationToken = default) =>
        ListSitesAsync(db, scope, actor.UserId, cancellationToken);

    /// <summary>
    /// The sites <paramref name="userId"/> with <paramref name="scope"/> may open a report for, ordered by name – shared by
    /// the report pages and the report e-mail (T30), which resolves the scope of each recipient.
    /// </summary>
    public static async Task<IReadOnlyList<ReportSite>> ListSitesAsync(
        IAppDbContext db, IAccessScope scope, Guid? userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(scope);
        List<Guid> teamSites = [.. scope.TeamMemberIds.Keys];
        var overviewSites = db.Sites.AsNoTracking().WhereBookingsManageable(scope, s => s.Id).Select(s => s.Id);
        var attendanceSites = db.Sites.AsNoTracking().WhereTeamsManageable(scope, s => s.Id).Select(s => s.Id);
        var sites = await db.Sites.AsNoTracking()
            .Where(s => overviewSites.Contains(s.Id) || attendanceSites.Contains(s.Id) || teamSites.Contains(s.Id))
            .OrderBy(s => s.Name)
            .Select(s => new { s.Id, s.Name, s.IsActive })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. sites
            .Select(s =>
            {
                var parts = Parts(scope, userId, s.Id);
                return new ReportSite(s.Id, s.Name, s.IsActive, parts.Overview, parts.Attendance, parts.SiteWide);
            })
            .Where(s => s.Overview || s.Attendance)];
    }

    public async Task<AdminResult<MonthlyReport>> BuildAsync(Guid siteId, int year, int month, CancellationToken cancellationToken = default)
    {
        var site = await db.Sites.AsNoTracking()
            .Where(s => s.Id == siteId)
            .Select(s => new { s.Id, s.Name, s.TimeZoneId })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (site is null)
        {
            return AdminResult<MonthlyReport>.From(AdminResult.NotFound());
        }

        using var _ = logger.BeginOperation("Admin", "BuildReport", site.Id);
        var parts = Parts(site.Id);
        if (!parts.Overview && !parts.Attendance)
        {
            LogForbidden(site.Id);
            return AdminResult<MonthlyReport>.From(AdminResult.Forbidden());
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(site.TimeZoneId);
        var today = SiteReach.DayOf(clock.UtcNow, zone);
        if (!IsValidMonth(year, month, today))
        {
            return AdminResult<MonthlyReport>.From(AdminResult.Invalid("Month", "Choose a month within five years from today."));
        }

        var from = new DateOnly(year, month, 1);
        var to = from.AddMonths(1).AddDays(-1);

        DashboardReport? overview = null;
        if (parts.Overview)
        {
            var result = await dashboard.GetReportAsync(new DashboardFilter(site.Id, from, to), cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return AdminResult<MonthlyReport>.From(result);
            }

            overview = result.Value;
        }

        AttendanceReport? people = null;
        if (parts.Attendance)
        {
            var result = await attendance.GetReportAsync(new AttendanceFilter(site.Id, from, to), cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return AdminResult<MonthlyReport>.From(result);
            }

            people = result.Value;
        }

        var userIds = (people?.People.Select(p => p.UserId) ?? [])
            .Concat(overview?.TopUsers.Select(u => u.UserId) ?? [])
            .Distinct()
            .ToList();
        var usernames = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users.AsNoTracking()
                .Where(u => userIds.Contains(u.Id))
                .Select(u => new { u.Id, u.DomainUsername })
                .ToDictionaryAsync(u => u.Id, u => u.DomainUsername, cancellationToken)
                .ConfigureAwait(false);

        var now = clock.UtcNow;
        return AdminResult<MonthlyReport>.Ok(new MonthlyReport(
            site.Id, site.Name, from, from, to, today, TimeZoneInfo.ConvertTime(now, zone), actor.Name,
            overview, people, usernames));
    }

    public async Task<AdminResult<MonthlyReport>> ViewAsync(Guid siteId, int year, int month, CancellationToken cancellationToken = default)
    {
        var built = await BuildAsync(siteId, year, month, cancellationToken).ConfigureAwait(false);
        if (!built.Succeeded)
        {
            return built;
        }

        var report = built.Value!;
        using var _ = logger.BeginOperation("Admin", "ViewReport", report.SiteId);
        await AuditAsync(report, AuditActions.ReportViewed, format: null, cancellationToken).ConfigureAwait(false);
        LogViewed(report.SiteId, MonthKey(report.Month), report.Attendance?.People.Count ?? 0);
        return built;
    }

    public async Task<AdminResult<ReportFile>> ExportAsync(MonthlyReportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var built = await BuildAsync(request.SiteId, request.Year, request.Month, cancellationToken).ConfigureAwait(false);
        if (!built.Succeeded)
        {
            return AdminResult<ReportFile>.From(built);
        }

        var report = built.Value!;
        using var _ = logger.BeginOperation("Admin", "ExportReport", report.SiteId);
        var missingPart = request.Format switch
        {
            ReportFormat.AttendanceCsv => report.Attendance is null,
            ReportFormat.OverviewCsv => report.Overview is null,
            _ => true,
        };
        if (missingPart)
        {
            LogFormatForbidden(request.Format, report.SiteId);
            return AdminResult<ReportFile>.From(AdminResult.Forbidden());
        }

        var file = Render(report, request.Format);
        await AuditAsync(report, AuditActions.ReportExported, request.Format, cancellationToken).ConfigureAwait(false);
        LogExported(request.Format, report.SiteId, MonthKey(report.Month), report.Attendance?.People.Count ?? 0);
        return AdminResult<ReportFile>.Ok(file);
    }

    /// <summary>The CSV file of <paramref name="report"/> in <paramref name="format"/> (no checks, no audit).</summary>
    public ReportFile Render(MonthlyReport report, ReportFormat format)
    {
        ArgumentNullException.ThrowIfNull(report);
        var stem = $"{Slug(report.SiteName)}-{MonthKey(report.Month)}";
        return format switch
        {
            ReportFormat.AttendanceCsv => new ReportFile($"attendance-{stem}.csv", MonthlyReportCsv.ContentType, MonthlyReportCsv.Attendance(report)),
            ReportFormat.OverviewCsv => new ReportFile($"overview-{stem}.csv", MonthlyReportCsv.ContentType, MonthlyReportCsv.Overview(report)),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown report format."),
        };
    }

    /// <summary>The default month of the report page: the last complete month.</summary>
    public static DateOnly DefaultMonth(DateOnly today) => new DateOnly(today.Year, today.Month, 1).AddMonths(-1);

    /// <summary>
    /// The report month for a statistics period (links from the dashboard and attendance pages): the month of
    /// <paramref name="to"/>, but not later than the last complete month and not before the month of <paramref name="from"/>.
    /// </summary>
    public static DateOnly MonthFor(DateOnly from, DateOnly to, DateOnly today)
    {
        var month = new DateOnly(to.Year, to.Month, 1);
        var lastComplete = DefaultMonth(today);
        var first = new DateOnly(from.Year, from.Month, 1);
        if (month > lastComplete)
        {
            month = lastComplete;
        }

        return month < first ? first : month;
    }

    /// <summary>A real month no more than <see cref="OccupancyQueries.MaxYearsFromToday"/> years from <paramref name="today"/>.</summary>
    public static bool IsValidMonth(int year, int month, DateOnly today)
    {
        if (month is < 1 or > 12 || year < today.Year - OccupancyQueries.MaxYearsFromToday || year > today.Year + OccupancyQueries.MaxYearsFromToday)
        {
            return false;
        }

        var start = new DateOnly(year, month, 1);
        return start.AddMonths(1) > today.AddYears(-OccupancyQueries.MaxYearsFromToday)
               && start <= today.AddYears(OccupancyQueries.MaxYearsFromToday);
    }

    /// <summary>A file-name-safe ASCII form of a site name ("Site Älvsjö" → "site-alvsjo").</summary>
    public static string Slug(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var builder = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "site" : slug[..Math.Min(slug.Length, 60)].TrimEnd('-');
    }

    private static string MonthKey(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private (bool Overview, bool Attendance, bool SiteWide) Parts(Guid siteId) => Parts(scope, actor.UserId, siteId);

    private static (bool Overview, bool Attendance, bool SiteWide) Parts(IAccessScope scope, Guid? userId, Guid siteId)
    {
        var siteWide = scope.CanSeeSiteAttendance(siteId);
        var teams = siteWide || (scope.IsGroupManager(siteId) && userId is not null);
        return (scope.CanManageBookings(siteId), teams, siteWide);
    }

    private async Task AuditAsync(MonthlyReport report, string action, ReportFormat? format, CancellationToken cancellationToken)
    {
        // Not an entity change, so the audit interceptor does not see it: the entry is written directly (append-only).
        var values = new Dictionary<string, object?>
        {
            ["Format"] = format?.ToString() ?? "Page",
            ["Month"] = MonthKey(report.Month),
            ["Overview"] = report.Overview is not null,
            ["Attendance"] = report.Attendance is null ? null : report.Attendance.SiteWide ? "Site" : "OwnTeams",
            ["People"] = format == ReportFormat.OverviewCsv ? 0 : report.Attendance?.People.Count ?? 0,
        };
        db.AuditEntries.Add(new AuditEntry
        {
            Timestamp = clock.UtcNow.ToUniversalTime(),
            UserId = actor.UserId,
            Username = actor.Name,
            EntityType = AuditEntityTypes.Report,
            EntityId = report.SiteId.ToString(),
            Action = action,
            NewValues = JsonSerializer.Serialize(values),
            SiteId = report.SiteId,
            CorrelationId = correlation.CorrelationId,
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action BuildReport denied for site {TargetSiteId}: no report part in the user's scope")]
    private partial void LogForbidden(Guid targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action ExportReport denied: format {Format} needs a part the user may not see on site {TargetSiteId}")]
    private partial void LogFormatForbidden(ReportFormat format, Guid targetSiteId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Monthly report viewed for site {TargetSiteId}, month {Month}, {PeopleCount} people")]
    private partial void LogViewed(Guid targetSiteId, string month, int peopleCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Monthly report exported as {Format} for site {TargetSiteId}, month {Month}, {PeopleCount} people")]
    private partial void LogExported(ReportFormat format, Guid targetSiteId, string month, int peopleCount);
}
