using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Domain.Users;
using OfficeBooking.Application.Admin.Dashboard;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Dashboard;

/// <summary>A period shortcut above the dashboard filter.</summary>
public sealed record DashboardPreset(string Label, DateOnly From, DateOnly To, string TestId);

/// <summary>
/// Admin dashboard (T21, ADR-052) for Site Managers, Site Admins and Global Admins (folder policy): key figures, a daily
/// chart and top lists for one site or all sites they manage. The site is authorized by <see cref="IDashboardQueries"/>
/// against the database.
/// </summary>
public class IndexModel(IDashboardQueries queries, IAdminOverviewQueries overview) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "site")]
    public Guid? SiteId { get; set; }

    [BindProperty(SupportsGet = true, Name = "from")]
    public DateOnly? From { get; set; }

    [BindProperty(SupportsGet = true, Name = "to")]
    public DateOnly? To { get; set; }

    /// <summary>Sites the user manages (site picker).</summary>
    public IReadOnlyList<AdministeredSite> Sites { get; private set; } = [];

    /// <summary>The report; <c>null</c> when the user manages no site.</summary>
    public DashboardReport? Report { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // The dashboard is for Power Users and up; Group Managers get attendance for their teams (T28, ADR-053).
        var all = await overview.ListAdministeredSitesAsync(cancellationToken);
        Sites = [.. all.Where(s => s.Role != AppRole.GroupManager)];
        if (Sites.Count == 0)
        {
            return all.Count > 0 ? Forbid() : Page();
        }

        if (SiteId is null && Sites.Count == 1)
        {
            SiteId = Sites[0].Id; // "All sites" adds nothing with a single site
        }

        var result = await queries.GetReportAsync(new DashboardFilter(SiteId, From, To), cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Report = result.Value!;
        return Page();
    }

    /// <summary>Period shortcuts relative to the report's "today".</summary>
    public IReadOnlyList<DashboardPreset> Presets
    {
        get
        {
            if (Report is null)
            {
                return [];
            }

            var today = Report.Today;
            var monthStart = new DateOnly(today.Year, today.Month, 1);
            return
            [
                new("Last 7 days", today.AddDays(-6), today, "preset-7"),
                new("Last 30 days", today.AddDays(-(DashboardQueries.DefaultDays - 1)), today, "preset-30"),
                new("This month", monthStart, monthStart.AddMonths(1).AddDays(-1), "preset-month"),
                new("Last month", monthStart.AddMonths(-1), monthStart.AddDays(-1), "preset-last-month"),
                new("Next 14 days", today, today.AddDays(13), "preset-next-14"),
            ];
        }
    }

    /// <summary>Route values for the current site and the given period.</summary>
    public Dictionary<string, string> RouteFor(DateOnly from, DateOnly to)
    {
        var values = new Dictionary<string, string>
        {
            ["from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        if (Report?.SiteId is { } site)
        {
            values["site"] = site.ToString();
        }

        return values;
    }

    /// <summary>Daily series for the chart script (rendered into a JSON data block, not executable script).</summary>
    public string ChartJson()
    {
        if (Report is null)
        {
            return "null";
        }

        var inv = CultureInfo.InvariantCulture;
        return JsonSerializer.Serialize(new
        {
            labels = Report.Days.Select(d => d.Date.ToString("ddd d MMM", inv)).ToArray(),
            dates = Report.Days.Select(d => d.Date.ToString("yyyy-MM-dd", inv)).ToArray(),
            bookings = Report.Days.Select(d => d.Bookings).ToArray(),
            percent = Report.Days.Select(d => d.Percent).ToArray(),
            open = Report.Days.Select(d => d.IsOpen).ToArray(),
        });
    }
}
