using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages;

/// <summary>
/// Home = "Book a desk" (T15, ADR-034): pick site → building → floor, a date and a slot; the grid shows every desk of the
/// floor as free / booked / mine / unavailable and a free desk is booked after a confirmation. The last floor is
/// remembered in a cookie. Managers of the site can also book for a colleague or an external guest (T17m, ADR-048).
/// </summary>
public class IndexModel(
    IDeskAvailabilityQueries queries,
    IBookingService bookings,
    IFloorPlanQueries plans,
    IProfileService profile,
    IBookingUserLookup users) : PageModel
{
    /// <summary>Cookie with the id of the floor shown last (functional, not personal data).</summary>
    public const string LastFloorCookie = "ob.lastFloor";

    [BindProperty(SupportsGet = true, Name = "site")]
    public Guid? SiteId { get; set; }

    [BindProperty(SupportsGet = true, Name = "building")]
    public Guid? BuildingId { get; set; }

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

    /// <summary>Desk to confirm without JavaScript (the grid links carry it; with JavaScript a dialog is used).</summary>
    [BindProperty(SupportsGet = true, Name = "desk")]
    public Guid? ConfirmDeskId { get; set; }

    /// <summary>Desk to highlight on the plan and in the grid ("Find colleague" link, T17o). Display only.</summary>
    [BindProperty(SupportsGet = true, Name = "highlight")]
    public Guid? HighlightDeskId { get; set; }

    /// <summary>The highlighted desk when it is on the shown floor.</summary>
    public DeskAvailability? HighlightDesk { get; private set; }

    public BookingLocations Locations { get; private set; } = new([]);

    public SiteOption? Site { get; private set; }

    public BuildingOption? Building { get; private set; }

    public FloorAvailability? Availability { get; private set; }

    /// <summary>Free desk picked for confirmation (no-JavaScript path), if any.</summary>
    public DeskAvailability? ConfirmDesk { get; private set; }

    /// <summary>The floor's plan (T17b), when it has one.</summary>
    public FloorPlanLayout? Plan { get; private set; }

    /// <summary>The user's chosen home site (T17k) – the default when nothing else picks a site.</summary>
    private Guid? HomeSiteId { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Locations = await queries.GetLocationsAsync(cancellationToken);
        HomeSiteId = await profile.GetHomeSiteIdAsync(cancellationToken);
        if (!ResolveLocation())
        {
            return Page();
        }

        var floorId = FloorId!.Value;
        Availability = await queries.GetFloorAvailabilityAsync(floorId, new BookingSelection(Date, Slot, Start, End), cancellationToken);
        if (Availability is null)
        {
            // Deactivated between the two queries – show the picker without a grid.
            return Page();
        }

        RememberFloor(floorId);
        Plan = await plans.GetLayoutAsync(floorId, cancellationToken);
        HighlightDesk = HighlightDeskId is { } highlight
            ? Availability.Areas.SelectMany(a => a.Desks).FirstOrDefault(d => d.Id == highlight)
            : null;
        ConfirmDesk = ConfirmDeskId is { } deskId && Availability.CanBookAny
            ? Availability.Areas.SelectMany(a => a.Desks).FirstOrDefault(d => d.Id == deskId && d.Status == DeskStatus.Free)
            : null;
        return Page();
    }

    /// <summary>
    /// Person picker of the booking dialog (managers only, T17m): <c>?handler=Users&amp;site=…&amp;q=…</c> → JSON list of
    /// "Display Name (DOMAIN\name)" texts. Users who do not manage the site get an empty list.
    /// </summary>
    public async Task<IActionResult> OnGetUsersAsync([FromQuery] string? q, CancellationToken cancellationToken)
    {
        var found = SiteId is { } siteId ? await users.SearchAsync(siteId, q, cancellationToken) : [];
        return new JsonResult(found.Select(u => u.Text));
    }

    public async Task<IActionResult> OnPostBookAsync([FromForm] BookDeskForm form, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(form);

        if (!ModelState.IsValid || form.Date is not { } date || form.Slot is not { } slot)
        {
            TempData.AddStatusMessage(StatusLevel.Danger, "The booking request was incomplete. Pick a date and a time and try again.");
            return RedirectToGrid(form);
        }

        var request = new BookingRequest(slot, date, form.Start, form.End);
        Guid? forUserId = null;
        GuestInput? guest = null;
        string? bookedFor = null;
        if (form.BookFor is BookFor.Colleague or BookFor.Guest)
        {
            if (form.BookFor == BookFor.Guest && string.IsNullOrWhiteSpace(form.GuestName))
            {
                TempData.AddStatusMessage(StatusLevel.Danger, "Enter the guest's name.");
                return RedirectToGrid(form);
            }

            // The colleague, or the guest's host (empty = the person booking).
            if (form.BookFor == BookFor.Colleague || !string.IsNullOrWhiteSpace(form.Person))
            {
                var person = await users.ResolveAsync(form.DeskId, form.Person, cancellationToken);
                if (person is null)
                {
                    TempData.AddStatusMessage(StatusLevel.Danger, form.BookFor == BookFor.Colleague
                        ? "Pick the colleague from the list (no active user matches what was entered)."
                        : "Pick the host from the list (no active user matches what was entered).");
                    return RedirectToGrid(form);
                }

                forUserId = person.Id;
                bookedFor = person.DisplayName;
            }

            if (form.BookFor == BookFor.Guest)
            {
                guest = new GuestInput(form.GuestName!, form.GuestCompany);
                bookedFor = $"guest {form.GuestName!.Trim()}";
            }
        }

        var result = await bookings.CreateAsync(new CreateBookingInput(form.DeskId, request, forUserId, guest), cancellationToken);
        if (result.Succeeded)
        {
            var booking = result.Booking!;
            var slotText = BookingDisplay.FormatSlot(booking.StartLocal, booking.EndLocal);
            TempData.AddStatusMessage(StatusLevel.Success, bookedFor is null
                ? $"Desk {booking.DeskCode} booked for {slotText}."
                : $"Desk {booking.DeskCode} booked for {bookedFor}, {slotText}.");
        }
        else
        {
            TempData.AddFailure(result);
        }

        return RedirectToGrid(form);
    }

    /// <summary>Query values that reproduce the current selection (for links and redirects).</summary>
    public Dictionary<string, string> RouteFor(Guid? deskId = null)
    {
        var values = new Dictionary<string, string>();
        if (Availability is { } a)
        {
            values["floor"] = a.FloorId.ToString();
            AddSlot(values, a.Request.Date, a.Request.Slot, a.Request.Start, a.Request.End);
        }

        if (deskId is { } id)
        {
            values["desk"] = id.ToString();
        }

        if (HighlightDesk is { } highlighted)
        {
            values["highlight"] = highlighted.Id.ToString();
        }

        return values;
    }

    /// <summary>
    /// Picks site, building and floor from the query (a higher level wins when the lower one does not belong to it, so
    /// changing the site resets building and floor), else the remembered floor, else the home site (T17k), else the first
    /// one. False = nothing to book.
    /// </summary>
    private bool ResolveLocation()
    {
        var requested = Locations.FindFloor(FloorId);
        var remembered = Guid.TryParse(Request.Cookies[LastFloorCookie], out var lastFloor) ? Locations.FindFloor(lastFloor) : null;

        Site = Locations.FindSite(SiteId) ?? requested?.Site ?? remembered?.Site ?? Locations.FindSite(HomeSiteId) ?? Locations.Sites.FirstOrDefault();
        if (Site is null)
        {
            return false;
        }

        Building = Site.Buildings.FirstOrDefault(b => b.Id == BuildingId)
            ?? InSite(requested)?.Building
            ?? InSite(remembered)?.Building
            ?? Site.Buildings[0];

        var floor = Building.Floors.FirstOrDefault(f => f.Id == FloorId)
            ?? Building.Floors.FirstOrDefault(f => f.Id == remembered?.Floor.Id)
            ?? Building.Floors[0];
        FloorId = floor.Id;
        return true;
    }

    private (SiteOption Site, BuildingOption Building, FloorOption Floor)? InSite((SiteOption Site, BuildingOption Building, FloorOption Floor)? found) =>
        found is { } value && value.Site.Id == Site!.Id ? value : null;

    private void RememberFloor(Guid floorId)
    {
        if (Request.Cookies[LastFloorCookie] == floorId.ToString())
        {
            return;
        }

        Response.Cookies.Append(LastFloorCookie, floorId.ToString(), new CookieOptions
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            MaxAge = TimeSpan.FromDays(365),
        });
    }

    private RedirectToPageResult RedirectToGrid(BookDeskForm form)
    {
        var values = new Dictionary<string, string>();
        if (form.FloorId is { } floorId)
        {
            values["floor"] = floorId.ToString();
        }

        AddSlot(values, form.Date, form.Slot, form.Start, form.End);
        return RedirectToPage("/Index", values);
    }

    internal static void AddSlot(Dictionary<string, string> values, DateOnly? date, BookingSlot? slot, TimeOnly? start, TimeOnly? end)
    {
        if (date is { } d)
        {
            values["date"] = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (slot is { } s)
        {
            values["slot"] = s.ToString();
        }

        if (slot == BookingSlot.Custom && start is { } from && end is { } to)
        {
            values["start"] = from.ToString("HH:mm", CultureInfo.InvariantCulture);
            values["end"] = to.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
    }
}

/// <summary>Who a booking is for (T17m): oneself, a colleague or an external guest – the last two for managers only.</summary>
public enum BookFor
{
    Self,
    Colleague,
    Guest,
}

/// <summary>Posted by the confirmation dialog. Times are in the desk's site local time.</summary>
public sealed class BookDeskForm
{
    public BookFor BookFor { get; set; }

    /// <summary>Colleague, or the guest's host (optional): "Display Name (DOMAIN\name)" from the picker or a sign-in name.</summary>
    [StringLength(400)]
    public string? Person { get; set; }

    [StringLength(Domain.Bookings.Booking.GuestNameMaxLength)]
    public string? GuestName { get; set; }

    [StringLength(Domain.Bookings.Booking.GuestCompanyMaxLength)]
    public string? GuestCompany { get; set; }

    [Required]
    public Guid DeskId { get; set; }

    /// <summary>Only used to return to the same grid; authorization uses the desk's site from the database.</summary>
    public Guid? FloorId { get; set; }

    [Required]
    public DateOnly? Date { get; set; }

    [Required]
    public BookingSlot? Slot { get; set; }

    public TimeOnly? Start { get; set; }

    public TimeOnly? End { get; set; }
}
