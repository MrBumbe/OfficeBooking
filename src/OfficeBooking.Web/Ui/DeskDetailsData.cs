using OfficeBooking.Application.Bookings;

namespace OfficeBooking.Web.Ui;

/// <summary>
/// Desk details for the booking dialog (T17f): one entry per desk of the floor, keyed by desk id, rendered as a JSON data
/// block (<c>_DeskDetailsData</c>) that <c>booking.js</c> reads. Values are inserted with <c>textContent</c> only.
/// </summary>
public static class DeskDetailsData
{
    public const string ElementId = "ob-desk-details";

    public static Dictionary<string, DeskDetailsEntry> For(FloorAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(availability);
        var entries = new Dictionary<string, DeskDetailsEntry>(StringComparer.Ordinal);
        foreach (var area in availability.Areas)
        {
            foreach (var desk in area.Desks)
            {
                entries[desk.Id.ToString()] = new DeskDetailsEntry(
                    desk.Label,
                    area.Name,
                    DeskGrid.StatusName(desk.Status),
                    DeskGrid.StatusText(desk.Status),
                    desk.BookedBy,
                    desk.Equipment,
                    desk.Note);
            }
        }

        return entries;
    }
}

/// <summary>One desk in the details data block (serialized camelCase).</summary>
public sealed record DeskDetailsEntry(
    string Label,
    string Area,
    string Status,
    string StatusText,
    string? BookedBy,
    IReadOnlyList<string> Equipment,
    string? Note);
