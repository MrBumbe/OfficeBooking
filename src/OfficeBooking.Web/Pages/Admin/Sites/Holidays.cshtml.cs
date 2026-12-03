using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>
/// A site's holidays (T33, ADR-063): the calendar the site follows, single holidays switched off for the site, and the
/// site's own closure days. Site Admins of the site and Global Admins (folder policy + service check on the site from the
/// database). Every action redirects back to the same year with a toast.
/// </summary>
public class HolidaysModel(ISiteHolidayAdminService service, IHolidayBookingFlags holidayBookings) : PageModel
{
    public SiteHolidaySettings Settings { get; private set; } = null!;

    /// <summary>Unconfirmed bookings on the site's holidays (T34).</summary>
    public IReadOnlyList<HolidayBookingFlag> HolidayBookings { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(Guid siteId, int? year, CancellationToken cancellationToken)
    {
        var result = await service.GetAsync(siteId, year, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Settings = result.Value!;
        HolidayBookings = await holidayBookings.GetAsync(Settings.SiteId, cancellationToken: cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostCalendarAsync(Guid siteId, int? year, [FromForm] Guid? calendarId, CancellationToken cancellationToken) =>
        this.Toast(
            await service.SetCalendarAsync(siteId, calendarId, cancellationToken),
            calendarId is null ? "The site follows no holiday calendar now." : "Holiday calendar saved.",
            () => Back(siteId, year));

    public async Task<IActionResult> OnPostSwitchOffAsync(Guid siteId, int? year, [FromForm] DateOnly date, CancellationToken cancellationToken) =>
        this.Toast(
            await service.SetHolidayOffAsync(siteId, date, true, cancellationToken),
            $"{BookingDisplay.FormatDay(date)} is an ordinary working day at this site now.",
            () => Back(siteId, year));

    public async Task<IActionResult> OnPostSwitchOnAsync(Guid siteId, int? year, [FromForm] DateOnly date, CancellationToken cancellationToken) =>
        this.Toast(
            await service.SetHolidayOffAsync(siteId, date, false, cancellationToken),
            $"{BookingDisplay.FormatDay(date)} is a holiday at this site again.",
            () => Back(siteId, year));

    public async Task<IActionResult> OnPostAddClosureAsync(Guid siteId, int? year, [FromForm] DateOnly? date, [FromForm] string? name, CancellationToken cancellationToken) =>
        this.Toast(
            await service.AddClosureDayAsync(siteId, date, name, cancellationToken),
            $"Closure day \"{name?.Trim()}\" added.",
            () => Back(siteId, date?.Year ?? year));

    public async Task<IActionResult> OnPostDeleteClosureAsync(Guid siteId, int? year, Guid closureId, CancellationToken cancellationToken) =>
        this.Toast(await service.DeleteClosureDayAsync(closureId, cancellationToken), "Closure day removed.", () => Back(siteId, year));

    private RedirectToPageResult Back(Guid siteId, int? year) => RedirectToPage("Holidays", new { siteId, year });
}
