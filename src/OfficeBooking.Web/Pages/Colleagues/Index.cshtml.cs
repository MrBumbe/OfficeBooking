using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Bookings;

namespace OfficeBooking.Web.Pages.Colleagues;

/// <summary>
/// "Find colleague" (T17o, ADR-049): search a colleague by name and see where they sit in the next 14 days, with a link
/// to the booking page that highlights the desk. Visibility rules live in <see cref="IColleagueFinder"/>.
/// </summary>
public class IndexModel(IColleagueFinder finder) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Query { get; set; }

    public ColleagueSearchResult? Result { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(Query))
        {
            Result = await finder.SearchAsync(Query, cancellationToken);
        }
    }

    /// <summary>Query values of the booking page showing <paramref name="booking"/>'s floor and time with the desk highlighted.</summary>
    public static Dictionary<string, string> FloorRoute(ColleagueBooking booking)
    {
        ArgumentNullException.ThrowIfNull(booking);
        var values = new Dictionary<string, string> { ["floor"] = booking.FloorId.ToString() };
        var view = booking.View;
        Pages.IndexModel.AddSlot(values, view.Date, view.Slot, view.Start, view.End);
        values["highlight"] = booking.DeskId.ToString();
        return values;
    }
}
