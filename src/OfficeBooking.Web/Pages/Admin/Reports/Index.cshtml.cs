using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Common;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Reports;

/// <summary>
/// Monthly report (T29, ADR-055): pick a site and a month, open the printable report (<c>/Admin/Reports/View</c> – the
/// browser saves it as PDF) or download a CSV file. What the report holds follows the dashboard and attendance pages;
/// <see cref="IMonthlyReportService"/> enforces it against the database and audits every view and download (the folder
/// policy only lets admins of any kind in). The page also holds the opt-in to the monthly e-mail with a link to the report
/// (T30, ADR-056).
/// </summary>
public class IndexModel(
    IMonthlyReportService reports,
    IReportSubscriptionService subscriptions,
    IProfileService profile,
    IClock clock) : PageModel
{
    public const string MonthFormat = "yyyy-MM";

    [BindProperty(SupportsGet = true, Name = "site")]
    public Guid? SiteId { get; set; }

    /// <summary>The month as <c>yyyy-MM</c> (the value of an <c>input type="month"</c>).</summary>
    [BindProperty(SupportsGet = true, Name = "month")]
    public string? Month { get; set; }

    [BindProperty(Name = "format")]
    public ReportFormat Format { get; set; }

    /// <summary>Sites the user may export a report for.</summary>
    public IReadOnlyList<ReportSite> Sites { get; private set; } = [];

    /// <summary>The selected site; <c>null</c> when there is none (Global Admin before the first site).</summary>
    public ReportSite? Site { get; private set; }

    /// <summary>Sites ticked in the e-mail form (<see cref="OnPostMailAsync"/>).</summary>
    [BindProperty(Name = "mailSites")]
    public List<Guid> MailSites { get; set; } = [];

    /// <summary>The user's report e-mail settings.</summary>
    public ReportSubscriptions? Mail { get; private set; }

    /// <summary>First day of the selected month.</summary>
    public DateOnly SelectedMonth { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) ?? Page();

    /// <summary>Saves the e-mail opt-in (the ticked sites) and returns to the page.</summary>
    public async Task<IActionResult> OnPostMailAsync(CancellationToken cancellationToken)
    {
        var result = await subscriptions.SaveAsync(MailSites, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        TempData.AddStatusMessage(
            result.Succeeded ? StatusLevel.Success : StatusLevel.Warning,
            result.Succeeded
                ? MailSites.Count == 0 ? "You will not get the monthly report by e-mail." : "Your monthly report e-mail is saved."
                : "The e-mail settings were changed at the same time – check them and save again.");
        return RedirectToPage(new { site = SiteId, month = Month });
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (await LoadAsync(cancellationToken) is { } failure)
        {
            return failure;
        }

        if (Site is null)
        {
            return Page();
        }

        if (!ModelState.IsValid || !Enum.IsDefined(Format))
        {
            ModelState.AddModelError(string.Empty, "Choose a CSV file.");
            return Page();
        }

        var result = await reports.ExportAsync(
            new MonthlyReportRequest(Site.Id, SelectedMonth.Year, SelectedMonth.Month, Format), cancellationToken);
        if (this.ToHttpFailure(result) is { } httpFailure)
        {
            return httpFailure;
        }

        if (!result.Succeeded)
        {
            ModelState.AddErrors(result, prefix: string.Empty);
            return Page();
        }

        var file = result.Value!;
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>The month for the form field (<c>yyyy-MM</c>).</summary>
    public string MonthValue => SelectedMonth.ToString(MonthFormat, CultureInfo.InvariantCulture);

    /// <summary>"November 2026".</summary>
    public string MonthLabel => SelectedMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>The selected month as a dashboard/attendance period (route values).</summary>
    public Dictionary<string, string> PeriodRoute => new()
    {
        ["site"] = Site?.Id.ToString() ?? string.Empty,
        ["from"] = SelectedMonth.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["to"] = SelectedMonth.AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    /// <summary><c>yyyy-MM</c> → the first day of that month, or <c>null</c>.</summary>
    public static DateOnly? ParseMonth(string? value) =>
        DateOnly.TryParseExact(value?.Trim(), MonthFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            ? month
            : null;

    /// <summary>Loads the sites and resolves the selected site and month; a failure result for a foreign/unknown site.</summary>
    private async Task<IActionResult?> LoadAsync(CancellationToken cancellationToken)
    {
        SelectedMonth = ParseMonth(Month) ?? MonthlyReportService.DefaultMonth(DateOnly.FromDateTime(clock.UtcNow.UtcDateTime));
        Sites = await reports.ListSitesAsync(cancellationToken);
        if (Sites.Count == 0)
        {
            return User.IsGlobalAdmin() ? null : Forbid();
        }

        if (SiteId is { } requested)
        {
            // A site outside the list is either unknown or not the user's – the service tells which (404/403).
            Site = Sites.FirstOrDefault(s => s.Id == requested);
            if (Site is null)
            {
                var check = await reports.BuildAsync(requested, SelectedMonth.Year, SelectedMonth.Month, cancellationToken);
                return this.ToHttpFailure(check) ?? Forbid();
            }
        }
        else
        {
            var home = await profile.GetHomeSiteIdAsync(cancellationToken);
            Site = Sites.FirstOrDefault(s => s.Id == home && s.IsActive) ?? Sites.FirstOrDefault(s => s.IsActive) ?? Sites[0];
        }

        Mail = await subscriptions.GetAsync(cancellationToken);
        return null;
    }
}
