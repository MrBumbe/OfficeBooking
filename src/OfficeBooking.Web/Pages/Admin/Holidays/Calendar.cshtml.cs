using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Holidays;

/// <summary>
/// One holiday calendar (T33, ADR-063) – Global Admins: the entries of a year, generate a year from the built-in rules,
/// import an iCal/CSV file, add or remove single holidays, rename, delete. Every action redirects back to the same year
/// with a toast.
/// </summary>
[Authorize(Policy = AppPolicies.RequireGlobalAdmin)]
[RequestSizeLimit(UploadRequestLimit)]
[RequestFormLimits(MultipartBodyLengthLimit = UploadRequestLimit)]
public class CalendarModel(IHolidayCalendarAdminService service, IHolidayBookingFlags holidayBookings) : PageModel
{
    /// <summary>The import file limit plus room for the multipart envelope.</summary>
    public const long UploadRequestLimit = HolidayImportParser.MaxFileBytes + (64 * 1024);

    public HolidayCalendarDetails Calendar { get; private set; } = null!;

    /// <summary>Unconfirmed bookings on holidays of the sites following this calendar (T34).</summary>
    public IReadOnlyList<HolidayBookingFlag> HolidayBookings { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(Guid id, int? year, CancellationToken cancellationToken)
    {
        var result = await service.GetAsync(id, year, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Calendar = result.Value!;
        HolidayBookings = await holidayBookings.GetAsync(calendarId: Calendar.Id, cancellationToken: cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostRenameAsync(Guid id, int? year, [FromForm] string? name, [FromForm] string? rowVersion, CancellationToken cancellationToken) =>
        this.Toast(await service.RenameAsync(id, name, rowVersion, cancellationToken), "Calendar renamed.", () => Back(id, year));

    public async Task<IActionResult> OnPostAddAsync(Guid id, int? year, [FromForm] DateOnly? date, [FromForm] string? name, CancellationToken cancellationToken) =>
        this.Toast(
            await service.AddEntryAsync(id, date, name, cancellationToken),
            $"Holiday \"{name?.Trim()}\" added.",
            () => Back(id, date?.Year ?? year));

    public async Task<IActionResult> OnPostDeleteEntryAsync(Guid id, int? year, Guid entryId, CancellationToken cancellationToken) =>
        this.Toast(await service.DeleteEntryAsync(entryId, cancellationToken), "Holiday removed.", () => Back(id, year));

    public async Task<IActionResult> OnPostGenerateAsync(Guid id, [FromForm] int generateYear, CancellationToken cancellationToken)
    {
        var result = await service.GenerateYearAsync(id, generateYear, cancellationToken);
        return Report(result, id, generateYear, $"for {generateYear}");
    }

    public async Task<IActionResult> OnPostImportAsync(Guid id, int? year, IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is not { Length: > 0 })
        {
            TempData.AddStatusMessage(StatusLevel.Danger, "Choose an iCal (.ics) or CSV file to import.");
            return Back(id, year);
        }

        if (file.Length > HolidayImportParser.MaxFileBytes)
        {
            TempData.AddStatusMessage(StatusLevel.Danger, $"The file is too large (max {HolidayImportParser.MaxFileBytes / 1024} KB).");
            return Back(id, year);
        }

        string content;
        await using (var stream = file.OpenReadStream())
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            content = await reader.ReadToEndAsync(cancellationToken);
        }

        var result = await service.ImportAsync(id, content, cancellationToken);
        return Report(result, id, year, "from the file");
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken cancellationToken) =>
        this.Toast(await service.DeleteAsync(id, cancellationToken), "Holiday calendar deleted.", () => RedirectToPage("Index"));

    /// <summary>Toast for generate/import: added, already present, and the first skipped lines.</summary>
    private IActionResult Report(AdminResult<HolidayAddOutcome> result, Guid id, int? year, string source)
    {
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (!result.Succeeded)
        {
            TempData.AddStatusMessage(StatusLevel.Danger, result.Outcome == AdminOutcome.Conflict
                ? AdminResults.ConflictMessage
                : string.Join(" ", result.Errors.Values));
            return Back(id, year);
        }

        var outcome = result.Value!;
        var text = new StringBuilder(outcome.Added == 0
            ? $"No new holidays {source}"
            : $"{outcome.Added} {(outcome.Added == 1 ? "holiday" : "holidays")} added {source}");
        if (outcome.AlreadyPresent > 0)
        {
            text.Append($" ({outcome.AlreadyPresent} {(outcome.AlreadyPresent == 1 ? "date was" : "dates were")} already in the calendar and kept as they are)");
        }

        text.Append('.');
        if (outcome.Problems.Count > 0)
        {
            text.Append(" Skipped: ").Append(string.Join(" ", outcome.Problems.Take(5)));
        }

        TempData.AddStatusMessage(outcome.Problems.Count > 0 ? StatusLevel.Warning : StatusLevel.Success, text.ToString());
        return Back(id, year);
    }

    private RedirectToPageResult Back(Guid id, int? year) => RedirectToPage("Calendar", new { id, year });
}
