using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Common;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Occupancy;

/// <summary>
/// Occupancy by date (T17): pick a site, a floor and a day; shows the occupancy of every floor of the site and, for the
/// chosen floor, who sits where per area (names only when the site's privacy setting allows it). Read only – booking
/// happens on <c>/</c>. Without a floor in the query the floor remembered by the booking page is used when it is on the site;
/// without a date the day picked today on this page or on the booking page (T38, ADR-074).
/// </summary>
public class IndexModel(
    IDeskAvailabilityQueries locations,
    IOccupancyQueries occupancy,
    IFloorPlanQueries plans,
    IProfileService profile,
    IClock clock) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "site")]
    public Guid? SiteId { get; set; }

    [BindProperty(SupportsGet = true, Name = "floor")]
    public Guid? FloorId { get; set; }

    [BindProperty(SupportsGet = true, Name = "date")]
    public DateOnly? Date { get; set; }

    public BookingLocations Locations { get; private set; } = new([]);

    public SiteOption? Site { get; private set; }

    public SiteOccupancy? Summary { get; private set; }

    public FloorOccupancy? Floor { get; private set; }

    /// <summary>The floor's plan (T17b), when it has one.</summary>
    public FloorPlanLayout? Plan { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Locations = await locations.GetLocationsAsync(cancellationToken);

        var requested = Locations.FindFloor(FloorId);
        var remembered = Guid.TryParse(Request.Cookies[LastFloorCookie], out var last) ? Locations.FindFloor(last) : null;
        var home = Locations.FindSite(await profile.GetHomeSiteIdAsync(cancellationToken));
        Site = Locations.FindSite(SiteId) ?? requested?.Site ?? remembered?.Site ?? home ?? Locations.Sites.FirstOrDefault();
        if (Site is null)
        {
            return Page();
        }

        var floors = Site.Buildings.SelectMany(b => b.Floors).ToList();
        var floor = floors.FirstOrDefault(f => f.Id == FloorId)
            ?? floors.FirstOrDefault(f => f.Id == remembered?.Floor.Id)
            ?? floors[0];
        FloorId = floor.Id;

        var picked = Request.Query.ContainsKey("date"); // an invalid date is a pick too: today, not the remembered day
        var today = SiteReach.Today(Site.TimeZoneId, clock.UtcNow);
        var lastDay = RememberedDay.Read(Request, today);
        Summary = await occupancy.GetSiteOccupancyAsync(Site.Id, picked ? Date : lastDay?.Date, cancellationToken);
        if (Summary is null)
        {
            return Page(); // deactivated between the two queries
        }

        if (picked)
        {
            RememberedDay.Write(HttpContext, RememberedDay.KeepingSlot(Summary.Date, Summary.Today, lastDay));
        }

        Floor = await occupancy.GetFloorOccupancyAsync(floor.Id, Summary.Date, cancellationToken);
        Plan = Floor is null ? null : await plans.GetLayoutAsync(floor.Id, cancellationToken);
        return Page();
    }

    /// <summary>Query values for this view on another day (or the same day when <paramref name="days"/> is 0).</summary>
    public Dictionary<string, string> RouteFor(int days = 0, Guid? floorId = null)
    {
        var values = new Dictionary<string, string>();
        if (Site is { } site)
        {
            values["site"] = site.Id.ToString();
        }

        if ((floorId ?? FloorId) is { } floor)
        {
            values["floor"] = floor.ToString();
        }

        if (Summary is { } summary)
        {
            values["date"] = summary.Date.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return values;
    }

    /// <summary>Link values for booking a desk on the shown floor and day (only for today or later).</summary>
    public Dictionary<string, string>? BookingRoute() =>
        Floor is { } floor && Summary is { } summary && summary.Date >= summary.Today
            ? new Dictionary<string, string>
            {
                ["floor"] = floor.FloorId.ToString(),
                ["date"] = summary.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            }
            : null;

    /// <summary>Floor remembered by the booking page (read only here).</summary>
    private const string LastFloorCookie = Pages.IndexModel.LastFloorCookie;
}
