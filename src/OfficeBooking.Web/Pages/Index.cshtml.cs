using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages;

/// <summary>
/// Home = "Book a desk" (T15, ADR-034): pick site → building → floor, a date and a slot; the grid shows every desk of the
/// floor as free / booked / mine / unavailable and a free desk is booked after a confirmation. The last floor is
/// remembered in a cookie.
/// </summary>
public class IndexModel(IDeskAvailabilityQueries queries, IBookingService bookings) : PageModel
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

    public BookingLocations Locations { get; private set; } = new([]);

    public SiteOption? Site { get; private set; }

    public BuildingOption? Building { get; private set; }

    public FloorAvailability? Availability { get; private set; }

    /// <summary>Free desk picked for confirmation (no-JavaScript path), if any.</summary>
    public DeskAvailability? ConfirmDesk { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Locations = await queries.GetLocationsAsync(cancellationToken);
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
        ConfirmDesk = ConfirmDeskId is { } deskId && Availability.CanBook
            ? Availability.Areas.SelectMany(a => a.Desks).FirstOrDefault(d => d.Id == deskId && d.Status == DeskStatus.Free)
            : null;
        return Page();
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
        var result = await bookings.CreateAsync(new CreateBookingInput(form.DeskId, request), cancellationToken);
        if (result.Succeeded)
        {
            var booking = result.Booking!;
            TempData.AddStatusMessage(StatusLevel.Success, $"Desk {booking.DeskCode} booked for {FormatSlot(booking.StartLocal, booking.EndLocal)}.");
        }
        else
        {
            TempData.AddStatusMessage(result.Outcome == BookingOutcome.Conflict ? StatusLevel.Warning : StatusLevel.Danger, result.Message!);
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

        return values;
    }

    /// <summary>"Thu 26 Nov 2026, 08:00–17:00" (site local time).</summary>
    public static string FormatSlot(DateTime startLocal, DateTime endLocal) =>
        string.Create(CultureInfo.InvariantCulture, $"{startLocal:ddd d MMM yyyy}, {startLocal:HH:mm}–{endLocal:HH:mm}");

    public static string SlotLabel(BookingSlot slot) => slot switch
    {
        BookingSlot.FullDay => "Full day",
        BookingSlot.Morning => "Morning",
        BookingSlot.Afternoon => "Afternoon",
        _ => "Custom time",
    };

    /// <summary>
    /// Picks site, building and floor from the query (a higher level wins when the lower one does not belong to it, so
    /// changing the site resets building and floor), else the remembered floor, else the first one. False = nothing to book.
    /// </summary>
    private bool ResolveLocation()
    {
        var requested = Locations.FindFloor(FloorId);
        var remembered = Guid.TryParse(Request.Cookies[LastFloorCookie], out var lastFloor) ? Locations.FindFloor(lastFloor) : null;

        Site = Locations.FindSite(SiteId) ?? requested?.Site ?? remembered?.Site ?? Locations.Sites.FirstOrDefault();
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

    private static void AddSlot(Dictionary<string, string> values, DateOnly? date, BookingSlot? slot, TimeOnly? start, TimeOnly? end)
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

/// <summary>Posted by the confirmation dialog. Times are in the desk's site local time.</summary>
public sealed class BookDeskForm
{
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
