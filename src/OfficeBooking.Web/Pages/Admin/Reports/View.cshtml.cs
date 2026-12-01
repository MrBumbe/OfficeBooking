using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Reports;

/// <summary>
/// The monthly report as a printable page (T29, ADR-055): "Print / Save as PDF" uses the browser – there is no
/// server-side PDF. Opening the page is audited as a view (= download); the rights are checked by
/// <see cref="IMonthlyReportService"/> on every request, so a link (later in an e-mail, T30) shows only what the signed-in
/// user may see.
/// </summary>
public class ViewModel(IMonthlyReportService reports) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "site")]
    public Guid SiteId { get; set; }

    [BindProperty(SupportsGet = true, Name = "month")]
    public string? Month { get; set; }

    public MonthlyReport? Report { get; private set; }

    /// <summary>Why the report could not be made (invalid month); shown instead of the report.</summary>
    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (IndexModel.ParseMonth(Month) is not { } month)
        {
            Error = "Choose a month (yyyy-mm).";
            return Page();
        }

        var result = await reports.ViewAsync(SiteId, month.Year, month.Month, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (!result.Succeeded)
        {
            Error = string.Join(" ", result.Errors.Values);
            return Page();
        }

        Report = result.Value!;
        return Page();
    }

    /// <summary>"November 2026".</summary>
    public static string MonthLabel(DateOnly month) => month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary><c>yyyy-MM</c> for links back to the picker.</summary>
    public static string MonthValue(DateOnly month) => month.ToString(IndexModel.MonthFormat, CultureInfo.InvariantCulture);
}
