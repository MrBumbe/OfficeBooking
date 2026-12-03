using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Bookings;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Application.Users;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Bookings;

/// <summary>
/// Bookings of a site (T17n, ADR-049) for its Site Managers, Site Admins and Global Admins: filter by date range, floor,
/// status and name; cancel or move any active booking (<see cref="IBookingService"/> – managers are not bound by the
/// cutoff). The site comes from the query string and is authorized by the service against the database. Bookings on a
/// holiday nobody confirmed are marked and can be kept (T34, <see cref="IHolidayBookingFlags"/>).
/// </summary>
public class IndexModel(
    ISiteBookingsQueries queries,
    IAdminOverviewQueries overview,
    IProfileService profile,
    IBookingService bookings,
    IHolidayBookingFlags holidayFlags) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "site")]
    public Guid? SiteId { get; set; }

    [BindProperty(SupportsGet = true, Name = "from")]
    public DateOnly? From { get; set; }

    [BindProperty(SupportsGet = true, Name = "to")]
    public DateOnly? To { get; set; }

    [BindProperty(SupportsGet = true, Name = "floor")]
    public Guid? FloorId { get; set; }

    [BindProperty(SupportsGet = true, Name = "status")]
    public SiteBookingStatusFilter? Status { get; set; }

    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Query { get; set; }

    [BindProperty(SupportsGet = true, Name = "user")]
    public Guid? UserId { get; set; }

    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNumber { get; set; } = 1;

    /// <summary>Only unconfirmed bookings on holidays (T34).</summary>
    [BindProperty(SupportsGet = true, Name = "holiday")]
    public bool HolidayOnly { get; set; }

    /// <summary>Sites the user manages (site picker).</summary>
    public IReadOnlyList<AdministeredSite> Sites { get; private set; } = [];

    /// <summary>The list; <c>null</c> when the user manages no site.</summary>
    public SiteBookingsList? List { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Sites = await overview.ListAdministeredSitesAsync(cancellationToken);
        if (SiteId is null)
        {
            var home = await profile.GetHomeSiteIdAsync(cancellationToken);
            SiteId = (Sites.FirstOrDefault(s => s.Id == home) ?? Sites.FirstOrDefault(s => s.IsActive) ?? Sites.FirstOrDefault())?.Id;
            if (SiteId is null)
            {
                return Page();
            }
        }

        var result = await queries.GetBookingsAsync(
            new SiteBookingsFilter(SiteId.Value, From, To, FloorId, Status ?? SiteBookingStatusFilter.Active, Query, UserId, PageNumber, HolidayOnly),
            cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        List = result.Value!;
        return Page();
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid bookingId, string? rowVersion, CancellationToken cancellationToken)
    {
        var result = await bookings.CancelAsync(bookingId, rowVersion, cancellationToken);
        if (result.Succeeded)
        {
            var booking = result.Booking!;
            TempData.AddStatusMessage(StatusLevel.Success,
                $"Booking of desk {booking.DeskCode}, {BookingDisplay.FormatSlot(booking.StartLocal, booking.EndLocal)} cancelled.");
        }
        else
        {
            TempData.AddFailure(result);
        }

        return RedirectToPage(RouteFor());
    }

    public async Task<IActionResult> OnPostKeepAsync(Guid bookingId, string? rowVersion, CancellationToken cancellationToken) =>
        this.Toast(
            await holidayFlags.KeepAsync(bookingId, rowVersion, cancellationToken),
            "Booking kept – it is no longer flagged for the holiday.",
            () => RedirectToPage(RouteFor()));

    /// <summary>Query values of the current list with changes (for links and redirects); empty values are left out.</summary>
    public Dictionary<string, string> RouteFor(int? page = null, Guid? user = null, bool clearUser = false)
    {
        var values = new Dictionary<string, string>();
        void Set(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                values[key] = value;
            }
        }

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Set("site", (List?.SiteId ?? SiteId)?.ToString());
        Set("from", (List?.From ?? From)?.ToString("yyyy-MM-dd", inv));
        Set("to", (List?.To ?? To)?.ToString("yyyy-MM-dd", inv));
        Set("floor", (List?.FloorId ?? FloorId)?.ToString());
        Set("status", (List?.Status ?? Status)?.ToString());
        Set("q", List?.Search ?? Query);
        Set("user", clearUser ? null : (user ?? List?.UserId ?? UserId)?.ToString());
        Set("holiday", (List?.HolidayOnly ?? HolidayOnly) ? "true" : null);
        Set("p", page is > 1 ? page.Value.ToString(inv) : null);
        return values;
    }

    /// <summary>This list's URL (return address for the move page).</summary>
    public string CurrentUrl => Url.Page("/Admin/Bookings/Index", RouteFor(List?.Page))!;

    /// <summary>"Guest: name (company)".</summary>
    public static string GuestLabel(SiteBookingItem booking)
    {
        ArgumentNullException.ThrowIfNull(booking);
        return booking.GuestCompany is { } company ? $"Guest: {booking.GuestName} ({company})" : $"Guest: {booking.GuestName}";
    }
}
