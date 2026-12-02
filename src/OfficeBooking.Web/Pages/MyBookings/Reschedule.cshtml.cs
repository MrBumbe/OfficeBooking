using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Bookings;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.MyBookings;

/// <summary>
/// Reschedule one of the user's own bookings (T16, ADR-035): pick a floor of the same site, a date and a slot; the grid
/// shows where the booking can go (the booking itself does not block its desk) and a free desk is confirmed like on the
/// booking page. Managers of the booking's site may also move other users' bookings from the site bookings list
/// (T17n, ADR-049); any other booking is 404 here.
/// </summary>
public class RescheduleModel(
    IMyBookingsQueries myBookings,
    ISiteBookingsQueries siteBookings,
    IDeskAvailabilityQueries availability,
    IBookingService bookings,
    IFloorPlanQueries plans) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "id")]
    public Guid Id { get; set; }

    [BindProperty(SupportsGet = true, Name = "floor")]
    public Guid? FloorId { get; set; }

    [BindProperty(SupportsGet = true, Name = "date")]
    public DateOnly? Date { get; set; }

    [BindProperty(SupportsGet = true, Name = "slot")]
    public BookingSlot? Slot { get; set; }

    [BindProperty(SupportsGet = true, Name = "start")]
    public TimeOnly? Start { get; set; }

    [BindProperty(SupportsGet = true, Name = "end")]
    public TimeOnly? End { get; set; }

    /// <summary>Desk to confirm without JavaScript.</summary>
    [BindProperty(SupportsGet = true, Name = "desk")]
    public Guid? ConfirmDeskId { get; set; }

    /// <summary>Where to go after the move (local URL only, e.g. the filtered site bookings list).</summary>
    [BindProperty(SupportsGet = true, Name = "returnUrl")]
    public string? ReturnUrl { get; set; }

    public MyBookingItem Booking { get; private set; } = null!;

    /// <summary>A manager moves someone else's booking (<see cref="MyBookingItem.OwnerName"/> is set).</summary>
    public bool IsManaged => Booking.OwnerName is not null;

    /// <summary>Link back to where the user came from: the return URL when it is local, else "My bookings".</summary>
    public string BackUrl => SafeReturnUrl ?? Url.Page("/MyBookings/Index")!;

    public string? SafeReturnUrl => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : null;

    /// <summary>Why the booking cannot be moved (shown instead of the grid), if it cannot.</summary>
    public string? BlockedReason { get; private set; }

    public SiteOption? Site { get; private set; }

    public FloorAvailability? Availability { get; private set; }

    public DeskAvailability? ConfirmDesk { get; private set; }

    /// <summary>The floor's plan (T17b), when it has one.</summary>
    public FloorPlanLayout? Plan { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var details = await myBookings.GetBookingAsync(Id, cancellationToken)
                      ?? await siteBookings.GetManagedBookingAsync(Id, cancellationToken);
        if (details is null)
        {
            return NotFound();
        }

        Booking = details.Booking;
        if (!Booking.IsActive)
        {
            BlockedReason = "This booking is no longer active.";
            return Page();
        }

        if (!Booking.CanChange)
        {
            BlockedReason = Booking.ChangeBlockedReason;
            return Page();
        }

        Site = (await availability.GetLocationsAsync(cancellationToken)).FindSite(Booking.SiteId);
        var floors = Site?.Buildings.SelectMany(b => b.Floors).ToList() ?? [];
        var floor = floors.FirstOrDefault(f => f.Id == FloorId) ?? floors.FirstOrDefault(f => f.Id == Booking.FloorId) ?? floors.FirstOrDefault();
        if (floor is null)
        {
            BlockedReason = "The site of this booking has no desks that can be booked right now.";
            return Page();
        }

        FloorId = floor.Id;
        var selection = Date is null && Slot is null
            ? FromRequest(details.CurrentRequest)
            : new BookingSelection(Date, Slot, Start, End, Id);
        // Moving one's own booking: the "book for others" mode of managers (T17m) does not apply here.
        Availability = await availability.GetFloorAvailabilityAsync(floor.Id, selection, cancellationToken) is { } found
            ? found with { CanManage = false }
            : null;
        ConfirmDesk = ConfirmDeskId is { } deskId && Availability is { CanBook: true }
            ? Availability.Areas.SelectMany(a => a.Desks).FirstOrDefault(d => d.Id == deskId && d.Status == DeskStatus.Free)
            : null;
        Plan = Availability is null ? null : await plans.GetLayoutAsync(floor.Id, cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostMoveAsync([FromForm] MoveBookingForm form, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(form);

        if (!ModelState.IsValid || form.Date is not { } date || form.Slot is not { } slot)
        {
            TempData.AddStatusMessage(StatusLevel.Danger, "The request was incomplete. Pick a date and a time and try again.");
            return RedirectToGrid(form);
        }

        var request = new BookingRequest(slot, date, form.Start, form.End);
        var result = await bookings.RescheduleAsync(Id, new RescheduleBookingInput(form.DeskId, request, form.RowVersion, form.ConfirmHoliday), cancellationToken);
        if (result.Succeeded)
        {
            var booking = result.Booking!;
            TempData.AddStatusMessage(StatusLevel.Success,
                $"Booking moved to desk {booking.DeskCode}, {BookingDisplay.FormatSlot(booking.StartLocal, booking.EndLocal)}.");
            return Back();
        }

        TempData.AddFailure(result);
        return result.Outcome is BookingOutcome.NotFound or BookingOutcome.Forbidden or BookingOutcome.InvalidState
            ? Back()
            : RedirectToGrid(form);
    }

    /// <summary>Query values that reproduce the current selection (for links).</summary>
    public Dictionary<string, string> RouteFor(Guid? deskId = null)
    {
        var values = BaseRoute();
        if (Availability is { } a)
        {
            values["floor"] = a.FloorId.ToString();
            Pages.IndexModel.AddSlot(values, a.Request.Date, a.Request.Slot, a.Request.Start, a.Request.End);
        }

        if (deskId is { } desk)
        {
            values["desk"] = desk.ToString();
        }

        return values;
    }

    private BookingSelection FromRequest(BookingRequest request) =>
        new(request.Date, request.Slot, request.Start, request.End, Id);

    private Dictionary<string, string> BaseRoute()
    {
        var values = new Dictionary<string, string> { ["id"] = Id.ToString() };
        if (SafeReturnUrl is { } returnUrl)
        {
            values["returnUrl"] = returnUrl;
        }

        return values;
    }

    private IActionResult Back() =>
        SafeReturnUrl is { } returnUrl ? LocalRedirect(returnUrl) : RedirectToPage("/MyBookings/Index");

    private RedirectToPageResult RedirectToGrid(MoveBookingForm form)
    {
        var values = BaseRoute();
        if (form.FloorId is { } floorId)
        {
            values["floor"] = floorId.ToString();
        }

        Pages.IndexModel.AddSlot(values, form.Date, form.Slot, form.Start, form.End);
        return RedirectToPage("/MyBookings/Reschedule", values);
    }
}

/// <summary>Posted by the move confirmation. Times are in the target desk's site local time.</summary>
public sealed class MoveBookingForm
{
    [Required]
    public Guid DeskId { get; set; }

    /// <summary>Only used to return to the same grid.</summary>
    public Guid? FloorId { get; set; }

    [Required]
    public DateOnly? Date { get; set; }

    [Required]
    public BookingSlot? Slot { get; set; }

    public TimeOnly? Start { get; set; }

    public TimeOnly? End { get; set; }

    /// <summary>Row version the user saw, so a booking changed meanwhile is not moved blindly.</summary>
    [Required]
    public string? RowVersion { get; set; }

    /// <summary>The user confirmed moving the booking to a public holiday or closure day (T33).</summary>
    public bool ConfirmHoliday { get; set; }
}
