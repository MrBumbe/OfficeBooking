using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.MyBookings;

/// <summary>
/// "My bookings" (T16, ADR-035): the signed-in user's upcoming bookings and history, with cancel (confirmation dialog,
/// or an inline confirmation without JavaScript) and a link to reschedule. Cancelled bookings stay in the history.
/// </summary>
public class IndexModel(IMyBookingsQueries queries, IBookingService bookings) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "tab")]
    public MyBookingsTab Tab { get; set; }

    [BindProperty(SupportsGet = true, Name = "p")] // "page" is reserved by Razor Pages routing
    public int PageNumber { get; set; } = 1;

    /// <summary>Booking to confirm the cancellation of without JavaScript (the Cancel links carry it).</summary>
    [BindProperty(SupportsGet = true, Name = "cancel")]
    public Guid? ConfirmCancelId { get; set; }

    public MyBookingsList List { get; private set; } = new(MyBookingsTab.Upcoming, [], 0, 0, 1, MyBookingsQueries.PageSize);

    /// <summary>Changeable booking picked for the inline cancel confirmation, if any.</summary>
    public MyBookingItem? ConfirmCancel { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        List = await queries.GetAsync(Tab, PageNumber, cancellationToken);
        ConfirmCancel = ConfirmCancelId is { } id ? List.Items.FirstOrDefault(b => b.Id == id && b.CanChange) : null;
    }

    public async Task<IActionResult> OnPostCancelAsync([FromForm] CancelBookingForm form, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (!ModelState.IsValid)
        {
            TempData.AddStatusMessage(StatusLevel.Danger, "The cancellation request was incomplete. Reload the page and try again.");
            return RedirectToList(form.Tab, form.ListPage);
        }

        var result = await bookings.CancelAsync(form.BookingId, form.RowVersion, cancellationToken);
        if (result.Succeeded)
        {
            var booking = result.Booking!;
            TempData.AddStatusMessage(StatusLevel.Success,
                $"Booking of desk {booking.DeskCode} for {BookingDisplay.FormatSlot(booking.StartLocal, booking.EndLocal)} cancelled.");
        }
        else
        {
            TempData.AddFailure(result);
        }

        return RedirectToList(form.Tab, form.ListPage);
    }

    /// <summary>Query values of a tab/page (default values are left out so URLs stay short).</summary>
    public static Dictionary<string, string> RouteFor(MyBookingsTab tab, int page = 1, Guid? cancel = null)
    {
        var values = new Dictionary<string, string>();
        if (tab != MyBookingsTab.Upcoming)
        {
            values["tab"] = tab.ToString();
        }

        if (page > 1)
        {
            values["p"] = page.ToString(CultureInfo.InvariantCulture);
        }

        if (cancel is { } id)
        {
            values["cancel"] = id.ToString();
        }

        return values;
    }

    private RedirectToPageResult RedirectToList(MyBookingsTab tab, int page) => RedirectToPage("/MyBookings/Index", RouteFor(tab, page));
}

/// <summary>Posted by the cancel confirmation. Tab/page only bring the user back to the same list.</summary>
public sealed class CancelBookingForm
{
    [Required]
    public Guid BookingId { get; set; }

    /// <summary>Row version the user saw; a booking changed meanwhile is not cancelled blindly.</summary>
    [Required]
    public string? RowVersion { get; set; }

    public MyBookingsTab Tab { get; set; }

    public int ListPage { get; set; } = 1;
}
