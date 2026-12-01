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

    /// <summary>
    /// Cancel several bookings at once (T17p). Without <c>Confirmed</c> the page shows an inline confirmation of the picked
    /// bookings (no JavaScript; with it a dialog confirms and posts <c>Confirmed=true</c> straight away). Each booking is
    /// cancelled on its own with the row version the user saw; the toast reports those that could not be cancelled.
    /// </summary>
    public async Task<IActionResult> OnPostCancelSelectedAsync([FromForm] CancelSelectedForm form, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(form);
        var ids = form.Selected.Distinct().ToList();
        if (!ModelState.IsValid || ids.Count > CancelSelectedForm.MaxBookings)
        {
            TempData.AddStatusMessage(StatusLevel.Danger, "The cancellation request was incomplete. Reload the page and try again.");
            return RedirectToList(form.Tab, form.ListPage);
        }

        if (ids.Count == 0)
        {
            TempData.AddStatusMessage(StatusLevel.Warning, "Select the bookings to cancel first.");
            return RedirectToList(form.Tab, form.ListPage);
        }

        Tab = form.Tab;
        PageNumber = form.ListPage;
        List = await queries.GetAsync(Tab, PageNumber, cancellationToken);
        if (!form.Confirmed)
        {
            ConfirmCancelSelected = [.. List.Items.Where(b => ids.Contains(b.Id) && b.CanChange)];
            if (ConfirmCancelSelected.Count == 0)
            {
                TempData.AddStatusMessage(StatusLevel.Warning, "None of the selected bookings can be cancelled any more.");
                return RedirectToList(form.Tab, form.ListPage);
            }

            return Page();
        }

        var shown = List.Items.ToDictionary(b => b.Id);
        var cancelled = new List<BookingSummary>();
        var failures = new List<(string Item, BookingResult Result)>();
        foreach (var id in ids)
        {
            var result = form.RowVersions.TryGetValue(id, out var version) && !string.IsNullOrEmpty(version)
                ? await bookings.CancelAsync(id, version, cancellationToken)
                : BookingResult.InvalidState("The cancellation request was incomplete.");
            if (result.Succeeded)
            {
                cancelled.Add(result.Booking!);
            }
            else
            {
                failures.Add((shown.TryGetValue(id, out var item)
                    ? $"desk {item.DeskCode} {BookingDisplay.FormatDay(DateOnly.FromDateTime(item.StartLocal))}"
                    : "a booking", result));
            }
        }

        var success = cancelled.Count == 0
            ? null
            : $"Cancelled {cancelled.Count} booking{(cancelled.Count == 1 ? "" : "s")}: " +
              string.Join(", ", cancelled.Select(b => $"desk {b.DeskCode} {BookingDisplay.FormatDay(DateOnly.FromDateTime(b.StartLocal))}")) + ".";
        TempData.AddBatchOutcome(success, "Not cancelled", failures);
        return RedirectToList(form.Tab, form.ListPage);
    }

    /// <summary>Bookings picked for the inline bulk-cancel confirmation (no-JavaScript path, T17p).</summary>
    public IReadOnlyList<MyBookingItem> ConfirmCancelSelected { get; private set; } = [];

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

/// <summary>Posted by "Cancel selected" (T17p). Tab/page only bring the user back to the same list.</summary>
public sealed class CancelSelectedForm
{
    /// <summary>More than a page of bookings in one request is not a real selection.</summary>
    public const int MaxBookings = 100;

    public List<Guid> Selected { get; set; } = [];

    /// <summary>Row version per shown booking (booking id → version the user saw).</summary>
    public Dictionary<Guid, string> RowVersions { get; set; } = [];

    /// <summary>False = show the confirmation first (no JavaScript).</summary>
    public bool Confirmed { get; set; }

    public MyBookingsTab Tab { get; set; }

    public int ListPage { get; set; } = 1;
}
