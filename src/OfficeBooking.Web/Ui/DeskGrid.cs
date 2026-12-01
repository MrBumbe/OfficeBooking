using OfficeBooking.Application.Bookings;

namespace OfficeBooking.Web.Ui;

/// <summary>
/// Model of the <c>_DeskGrid</c> partial: the desks of a floor per area. A free desk links to
/// <see cref="ConfirmUrl"/> (no-JavaScript confirmation) and carries <c>data-ob-book</c> for the dialog.
/// </summary>
/// <param name="Availability">Floor and slot to show.</param>
/// <param name="ConfirmUrl">URL of the inline confirmation for a desk id.</param>
/// <param name="ActionLabel">Verb for the tile's accessible name ("Book desk", "Move to desk").</param>
/// <param name="CurrentDeskId">Desk of the booking being moved (marked "Current"), if any.</param>
/// <param name="HighlightDeskId">Desk to highlight ("Find colleague" link, T17o), if any.</param>
public sealed record DeskGrid(
    FloorAvailability Availability,
    Func<Guid, string> ConfirmUrl,
    string ActionLabel = "Book desk",
    Guid? CurrentDeskId = null,
    Guid? HighlightDeskId = null)
{
    /// <summary>Text appended to a highlighted desk's accessible name.</summary>
    public const string HighlightText = " (highlighted)";

    public static string StatusName(DeskStatus status) => status switch
    {
        DeskStatus.Free => "free",
        DeskStatus.Booked => "booked",
        DeskStatus.Mine => "mine",
        _ => "unavailable",
    };

    public static string StatusText(DeskStatus status) => status switch
    {
        DeskStatus.Free => "Free",
        DeskStatus.Booked => "Booked",
        DeskStatus.Mine => "Yours",
        _ => "Not bookable",
    };
}
