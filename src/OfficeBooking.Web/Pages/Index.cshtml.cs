using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages;

/// <summary>
/// Home = "Book a desk" (T15, ADR-034): pick site → building → floor, a date and a slot; the grid shows every desk of the
/// floor as free / booked / mine / unavailable and a free desk is booked after a confirmation. The last floor is
/// remembered in a cookie, the picked day and slot until the end of that day (T38, ADR-074). Managers of the site can
/// also book for a colleague or an external guest (T17m, ADR-048).
/// </summary>
public class IndexModel(
    IDeskAvailabilityQueries queries,
    IBookingService bookings,
    IFloorPlanQueries plans,
    IProfileService profile,
    IBookingUserLookup users,
    IClock clock) : PageModel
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

    /// <summary>Days the inline confirmation can book the desk on (no-JavaScript path of the multi-day booking, T17p).</summary>
    public DeskDays? ConfirmDeskDays { get; private set; }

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
        var dayPicked = Request.Query.ContainsKey("date") || Request.Query.ContainsKey("slot");
        var rememberedDate = UseRememberedDay();
        Availability = await queries.GetFloorAvailabilityAsync(floorId, Selection, cancellationToken);
        if (rememberedDate && Availability is { } shown && shown.Request.Date > shown.Options.LastDate)
        {
            // Remembered from a site that lets users book further ahead: this floor's default day instead.
            Date = null;
            Availability = await queries.GetFloorAvailabilityAsync(floorId, Selection, cancellationToken);
        }

        if (Availability is null)
        {
            // Deactivated between the two queries – show the picker without a grid.
            return Page();
        }

        RememberFloor(floorId);
        if (dayPicked)
        {
            RememberDay(Availability);
        }

        Plan = await plans.GetLayoutAsync(floorId, cancellationToken);
        HighlightDesk = HighlightDeskId is { } highlight
            ? Availability.Areas.SelectMany(a => a.Desks).FirstOrDefault(d => d.Id == highlight)
            : null;
        ConfirmDesk = ConfirmDeskId is { } deskId && Availability.CanBookAny
            ? Availability.Areas.SelectMany(a => a.Desks).FirstOrDefault(d => d.Id == deskId && d.Status == DeskStatus.Free)
            : null;
        ConfirmDeskDays = ConfirmDesk is { } picked
            ? await queries.GetDeskDaysAsync(picked.Id, Selection, cancellationToken)
            : null;
        return Page();
    }

    /// <summary>
    /// Multi-day picker of the booking dialog (T17p, T32): <c>?handler=DeskDays&amp;desk=…&amp;date=…&amp;slot=…</c> → the
    /// desk's days for the slot as a <see cref="DeskDayCalendar"/> (JSON). 404 for a desk the user cannot book.
    /// </summary>
    public async Task<IActionResult> OnGetDeskDaysAsync(CancellationToken cancellationToken)
    {
        if (ConfirmDeskId is not { } deskId || await queries.GetDeskDaysAsync(deskId, Selection, cancellationToken) is not { } found)
        {
            return NotFound();
        }

        return new JsonResult(DeskDayCalendar.Build(found), CalendarJson);
    }

    private static readonly JsonSerializerOptions CalendarJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private BookingSelection Selection => new(Date, Slot, Start, End);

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

        // Several days (T17p): the same desk and slot on each picked day, one booking each; days that fail are reported.
        var days = form.Dates.Distinct().Order().ToList();
        if (days.Count > DeskAvailabilityQueries.MaxPickerDays)
        {
            TempData.AddStatusMessage(StatusLevel.Danger, $"Pick at most {DeskAvailabilityQueries.MaxPickerDays} days.");
            return RedirectToGrid(form);
        }

        if (days.Count > 1)
        {
            await BookDaysAsync(form, request, days, forUserId, guest, bookedFor, cancellationToken);
            return RedirectToGrid(form);
        }

        if (days.Count == 1)
        {
            request = request with { Date = days[0] };
        }

        var result = await bookings.CreateAsync(
            new CreateBookingInput(form.DeskId, request, forUserId, guest, form.ConfirmHoliday), cancellationToken);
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

    private async Task BookDaysAsync(
        BookDeskForm form, BookingRequest request, List<DateOnly> days, Guid? forUserId, GuestInput? guest, string? bookedFor,
        CancellationToken cancellationToken)
    {
        var booked = new List<BookingSummary>();
        var failures = new List<(string Item, BookingResult Result)>();
        foreach (var day in days)
        {
            var result = await bookings.CreateAsync(
                new CreateBookingInput(form.DeskId, request with { Date = day }, forUserId, guest, form.ConfirmHoliday), cancellationToken);
            if (result.Succeeded)
            {
                booked.Add(result.Booking!);
                continue;
            }

            failures.Add((BookingDisplay.FormatDay(day), result));
            if (result.Outcome is BookingOutcome.Forbidden or BookingOutcome.NotFound)
            {
                // Same answer for every other day: report the remaining days without asking again.
                failures.AddRange(days.Where(d => d > day).Select(d => (BookingDisplay.FormatDay(d), result)));
                break;
            }
        }

        string? success = null;
        if (booked.Count > 0)
        {
            var first = booked[0];
            var target = bookedFor is null ? "" : $" for {bookedFor}";
            var dayList = string.Join(", ", booked.Select(b => BookingDisplay.FormatDay(DateOnly.FromDateTime(b.StartLocal))));
            success = $"Desk {first.DeskCode} booked{target} on {booked.Count} day{(booked.Count == 1 ? "" : "s")} " +
                $"({BookingDisplay.FormatTimes(first.StartLocal, first.EndLocal)}): {dayList}.";
        }

        TempData.AddBatchOutcome(success, "Not booked", failures);
    }

    /// <summary>
    /// Query values of the shown selection on another day (the day arrows, T17p); the desk to confirm and the highlight are
    /// left out. <c>null</c> when <paramref name="days"/> leads outside the bookable range.
    /// </summary>
    public Dictionary<string, string>? DayRoute(int days)
    {
        if (Availability is not { } a || DayTarget(days) is not { } date)
        {
            return null;
        }

        var values = new Dictionary<string, string> { ["floor"] = a.FloorId.ToString() };
        AddSlot(values, date, a.Request.Slot, a.Request.Start, a.Request.End);
        return values;
    }

    /// <summary>The day a day arrow leads to (weekends skipped unless allowed), or <c>null</c> outside the bookable range.</summary>
    public DateOnly? DayTarget(int days)
    {
        if (Availability is not { } a)
        {
            return null;
        }

        var o = a.Options;
        var date = days == 0 ? o.Today : a.Request.Date.AddDays(days);
        var step = days < 0 ? -1 : 1;
        while (!o.AllowWeekends && date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            date = date.AddDays(step);
        }

        return date < o.Today || date > o.LastDate ? null : date;
    }

    /// <summary>Name of the holiday a day arrow leads to (T33), or <c>null</c>.</summary>
    public string? DayHoliday(int days) =>
        Availability is { } a && DayTarget(days) is { } date ? a.Holidays.GetValueOrDefault(date) : null;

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

    /// <summary>
    /// Fills the date and slot from the day remembered today (T38, ADR-074) when the query has none (an invalid value in the
    /// query still means "picked": the default applies) – a remembered date only when it is not in the past. True when the
    /// date came from the cookie.
    /// </summary>
    private bool UseRememberedDay()
    {
        var today = SiteReach.Today(Site!.TimeZoneId, clock.UtcNow);
        if (RememberedDay.Read(Request, today) is not { } remembered)
        {
            return false;
        }

        if (!Request.Query.ContainsKey("slot") && remembered.Slot is { } slot)
        {
            Slot = slot;
            Start = remembered.Start;
            End = remembered.End;
        }

        if (!Request.Query.ContainsKey("date") && remembered.Date >= today)
        {
            Date = remembered.Date;
            return true;
        }

        return false;
    }

    /// <summary>Remembers a day the user picked (T38) when it can be booked on: today … the last bookable day.</summary>
    private void RememberDay(FloorAvailability shown)
    {
        var request = shown.Request;
        if (request.Date >= shown.Options.Today && request.Date <= shown.Options.LastDate)
        {
            RememberedDay.Write(HttpContext, new RememberedDay(request.Date, request.Slot, request.Start, request.End, shown.Options.Today));
        }
    }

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

    /// <summary>
    /// Days picked in "Book more than one day" (T17p); empty = only <see cref="Date"/>. The slot is the same on each day.
    /// </summary>
    public List<DateOnly> Dates { get; set; } = [];

    [Required]
    public BookingSlot? Slot { get; set; }

    public TimeOnly? Start { get; set; }

    public TimeOnly? End { get; set; }

    /// <summary>
    /// The user confirmed booking a public holiday or closure day of the site (T33, ADR-063); without it such days are not
    /// booked and the toast asks for the confirmation.
    /// </summary>
    public bool ConfirmHoliday { get; set; }
}
