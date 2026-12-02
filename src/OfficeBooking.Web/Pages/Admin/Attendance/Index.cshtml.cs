using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Attendance;
using OfficeBooking.Application.Users;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Attendance;

/// <summary>A period shortcut above the attendance filter.</summary>
public sealed record AttendancePreset(string Label, DateOnly From, DateOnly To, string TestId);

/// <summary>
/// Attendance statistics (T28, ADR-053, ADR-054): booked days per person, team and month on one site. Site Managers,
/// Site Admins and Global Admins see the whole site, Group Managers their own teams. Every rule – site, team, people –
/// is enforced by <see cref="IAttendanceQueries"/> against the database (the folder policy only lets admins of any kind in).
/// </summary>
public class IndexModel(IAttendanceQueries queries, IProfileService profile) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "site")]
    public Guid? SiteId { get; set; }

    [BindProperty(SupportsGet = true, Name = "team")]
    public Guid? TeamId { get; set; }

    [BindProperty(SupportsGet = true, Name = "from")]
    public DateOnly? From { get; set; }

    [BindProperty(SupportsGet = true, Name = "to")]
    public DateOnly? To { get; set; }

    /// <summary>Page of the per-person table (T25: a site-wide report can list thousands of people).</summary>
    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNumber { get; set; } = 1;

    /// <summary>Show only people with few or no booked days in the per-person table.</summary>
    [BindProperty(SupportsGet = true, Name = "low")]
    public bool LowOnly { get; set; }

    /// <summary>People per page of the per-person table.</summary>
    public const int PageSize = 100;

    /// <summary>People listed in the "few or no booked days" card; the rest are reached through <see cref="LowOnly"/>.</summary>
    public const int LowPreviewCount = 10;

    /// <summary>The people of the per-person table on this page (after the <see cref="LowOnly"/> filter).</summary>
    public IReadOnlyList<AttendancePerson> ShownPeople { get; private set; } = [];

    /// <summary>People in the per-person table over all pages (after the <see cref="LowOnly"/> filter).</summary>
    public int ShownPeopleCount { get; private set; }

    public int PageCount => ShownPeopleCount == 0 ? 1 : (ShownPeopleCount + PageSize - 1) / PageSize;

    /// <summary>Sites the user may see attendance for (site picker).</summary>
    public IReadOnlyList<AttendanceSite> Sites { get; private set; } = [];

    /// <summary>The report; <c>null</c> when there is no site to show (Global Admin before the first site).</summary>
    public AttendanceReport? Report { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Sites = await queries.ListSitesAsync(cancellationToken);
        if (Sites.Count == 0)
        {
            // Power Users (dashboard only) and anyone else without a team or a site-wide role here.
            return User.IsGlobalAdmin() ? Page() : Forbid();
        }

        if (SiteId is null)
        {
            var home = await profile.GetHomeSiteIdAsync(cancellationToken);
            SiteId = Sites.FirstOrDefault(s => s.Id == home && s.IsActive)?.Id
                     ?? Sites.FirstOrDefault(s => s.IsActive)?.Id
                     ?? Sites[0].Id;
        }

        var result = await queries.GetReportAsync(new AttendanceFilter(SiteId.Value, From, To, TeamId), cancellationToken);
        if (result.Outcome == AdminOutcome.NotFound && TeamId is not null)
        {
            // A team of another site (the site was changed in the filter): show the whole site instead.
            TeamId = null;
            result = await queries.GetReportAsync(new AttendanceFilter(SiteId.Value, From, To), cancellationToken);
        }

        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Report = result.Value!;
        var people = LowOnly ? Report.People.Where(p => p.Level != AttendanceLevel.Normal).ToList() : Report.People;
        ShownPeopleCount = people.Count;
        PageNumber = Math.Clamp(PageNumber, 1, PageCount);
        ShownPeople = [.. people.Skip((PageNumber - 1) * PageSize).Take(PageSize)];
        return Page();
    }

    /// <summary>Route values of the current report for another page of the per-person table.</summary>
    public Dictionary<string, string> RouteForPage(int page, bool? lowOnly = null)
    {
        var values = Report is null ? [] : RouteFor(Report.From, Report.To);
        values["p"] = page.ToString(CultureInfo.InvariantCulture);
        if (lowOnly ?? LowOnly)
        {
            values["low"] = "true";
        }

        return values;
    }

    /// <summary>Period shortcuts in whole months, relative to the site's today.</summary>
    public IReadOnlyList<AttendancePreset> Presets
    {
        get
        {
            if (Report is null)
            {
                return [];
            }

            var month = new DateOnly(Report.Today.Year, Report.Today.Month, 1);
            var monthEnd = month.AddMonths(1).AddDays(-1);
            return
            [
                new("This month", month, monthEnd, "preset-month"),
                new("Last month", month.AddMonths(-1), month.AddDays(-1), "preset-last-month"),
                new("Last 3 months", month.AddMonths(-2), monthEnd, "preset-3"),
                new("Last 6 months", month.AddMonths(-5), monthEnd, "preset-6"),
                new("Last 12 months", month.AddMonths(-11), monthEnd, "preset-12"),
            ];
        }
    }

    /// <summary>Route values for the current site (and team unless <paramref name="team"/> is given) and a period.</summary>
    public Dictionary<string, string> RouteFor(DateOnly from, DateOnly to, Guid? team = null, bool keepTeam = true)
    {
        var values = new Dictionary<string, string>
        {
            ["from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        if (Report is not null)
        {
            values["site"] = Report.SiteId.ToString();
            if ((team ?? (keepTeam ? Report.TeamId : null)) is { } t)
            {
                values["team"] = t.ToString();
            }
        }

        return values;
    }

    /// <summary>Column header for a month, e.g. "Nov 2026".</summary>
    public static string MonthLabel(AttendanceMonth month)
    {
        ArgumentNullException.ThrowIfNull(month);
        return month.Start.ToString("MMM yyyy", CultureInfo.InvariantCulture);
    }
}
