using System.Globalization;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Web.Endpoints;

namespace OfficeBooking.Web.Ui;

/// <summary>
/// Model of the <c>_FloorPlan</c> partial (T17b): the floor plan image with desk markers coloured by status and the area
/// rectangles. Only desks that are both in the view (active, bookable type) and placed on the plan get a marker; the
/// desk grid below stays the complete, keyboard-friendly list.
/// </summary>
public sealed record FloorPlanView(
    string ImageUrl,
    string Caption,
    int Width,
    int Height,
    IReadOnlyList<FloorPlanMarker> Markers,
    IReadOnlyList<FloorPlanAreaShape> Areas,
    int UnplacedCount,
    bool ShowLabels = false,
    PlanDeskFill DeskFill = PlanDeskFill.Translucent)
{
    /// <summary>Markers that cannot be booked open the desk dialog with details only (T17f; pages with that dialog).</summary>
    public bool OpensDetails { get; init; }

    /// <summary>Booking / reschedule view: a free desk (when the slot can be booked) links to <paramref name="confirmUrl"/> and opens the dialog.</summary>
    public static FloorPlanView ForAvailability(
        FloorPlanLayout layout,
        FloorAvailability availability,
        Func<Guid, string> confirmUrl,
        string actionLabel = "Book desk",
        Guid? currentDeskId = null,
        Guid? highlightDeskId = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(availability);
        ArgumentNullException.ThrowIfNull(confirmUrl);

        var markers = new List<FloorPlanMarker>();
        var unplaced = 0;
        foreach (var desk in availability.Areas.SelectMany(a => a.Desks))
        {
            if (!layout.Desks.TryGetValue(desk.Id, out var position))
            {
                unplaced++;
                continue;
            }

            var status = DeskGrid.StatusName(desk.Status);
            var current = desk.Id == currentDeskId;
            var text = DeskGrid.StatusText(desk.Status) + (current ? " · current" : string.Empty);
            var bookable = desk.Status == DeskStatus.Free && availability.CanBookAny;
            var highlighted = desk.Id == highlightDeskId;
            var mark = highlighted ? DeskGrid.HighlightText : string.Empty;
            var description = desk.BookedBy is { Length: > 0 } person ? $"{desk.Label}{mark}: {text} – {person}" : $"{desk.Label}{mark}: {text}";
            markers.Add(new FloorPlanMarker(
                desk.Id, desk.Code, desk.Label, position, status, description,
                bookable ? confirmUrl(desk.Id) : null,
                bookable ? $"{actionLabel} {desk.Label}{(current ? " (current desk)" : string.Empty)}{mark}" : null,
                current) { IsHighlighted = highlighted });
        }

        return Create(layout, $"Floor plan of {availability.FloorName}, {availability.BuildingName}", markers, AreaShapes(layout, availability.Areas.Select(a => (a.Id, a.Name))), unplaced)
            with { OpensDetails = true };
    }

    /// <summary>Occupancy view: read-only markers; the description lists the day's bookings (and who, when visible).</summary>
    public static FloorPlanView ForOccupancy(FloorPlanLayout layout, FloorOccupancy occupancy)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(occupancy);

        var markers = new List<FloorPlanMarker>();
        var unplaced = 0;
        foreach (var desk in occupancy.Areas.SelectMany(a => a.Desks))
        {
            if (!layout.Desks.TryGetValue(desk.Id, out var position))
            {
                unplaced++;
                continue;
            }

            var mine = desk.Bookings.Any(b => b.IsMine);
            var status = mine ? "mine" : desk.IsOccupied ? "booked" : desk.IsBookable ? "free" : "unavailable";
            var text = mine ? "Yours" : desk.IsOccupied ? "Booked" : desk.IsBookable ? "Free" : "Not bookable";
            var bookings = desk.Bookings.Select(b =>
            {
                var who = b.IsMine ? "you" : b.BookedBy;
                var times = BookingDisplay.FormatTimes(b.StartLocal, b.EndLocal);
                return string.IsNullOrEmpty(who) ? times : $"{times} {who}";
            });
            var description = desk.Bookings.Count > 0 ? $"{desk.Label}: {text} ({string.Join(", ", bookings)})" : $"{desk.Label}: {text}";
            markers.Add(new FloorPlanMarker(desk.Id, desk.Code, desk.Label, position, status, description, null, null, false));
        }

        return Create(layout, $"Floor plan of {occupancy.FloorName}, {occupancy.BuildingName}", markers, AreaShapes(layout, occupancy.Areas.Select(a => (a.Id, a.Name))), unplaced);
    }

    /// <summary>CSS percentage of a plan fraction (invariant culture, 2 decimals).</summary>
    public static string Percent(double fraction) => (fraction * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";

    /// <summary>
    /// Style of a desk marker (rendered as <c>data-ob-style</c> and applied by site.js – CSP allows no inline styles, T22): its centre, and for a desk shape (T17g) its width (% of the image width – the stage
    /// is as wide as the image), its proportions (<c>aspect-ratio</c>, both sides are fractions of the image width) and its
    /// rotation (<c>--ob-desk-rot</c>, used by the CSS transform).
    /// </summary>
    public static string MarkerStyle(PlanDeskPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var style = $"left: {Percent(placement.X)}; top: {Percent(placement.Y)};";
        if (placement is not { Width: { } width, Height: { } height })
        {
            return style;
        }

        var inv = CultureInfo.InvariantCulture;
        return style
            + $" width: {(width * 100).ToString("0.###", inv)}%;"
            + $" aspect-ratio: {width.ToString("0.####", inv)} / {height.ToString("0.####", inv)};"
            + $" --ob-desk-rot: {placement.Rotation.ToString("0.#", inv)}deg;";
    }

    private static FloorPlanView Create(
        FloorPlanLayout layout,
        string caption,
        List<FloorPlanMarker> markers,
        IReadOnlyList<FloorPlanAreaShape> areas,
        int unplaced) =>
        new(FloorPlanEndpoints.ImageUrl(layout.FloorPlanId, layout.ImageVersion), caption, layout.Width, layout.Height, markers, areas, unplaced, layout.ShowDeskLabels, layout.DeskFill);

    private static List<FloorPlanAreaShape> AreaShapes(FloorPlanLayout layout, IEnumerable<(Guid Id, string Name)> areas) =>
        [.. areas.Where(a => layout.Areas.ContainsKey(a.Id)).Select(a => new FloorPlanAreaShape(a.Name, layout.Areas[a.Id]))];
}

/// <summary>A desk marker. <c>Href</c>/<c>ActionLabel</c> are set when the desk can be booked from the plan.</summary>
public sealed record FloorPlanMarker(
    Guid DeskId,
    string Code,
    string Label,
    PlanDeskPlacement Position,
    string Status,
    string Description,
    string? Href,
    string? ActionLabel,
    bool IsCurrent)
{
    /// <summary>Highlighted desk ("Find colleague" link, T17o).</summary>
    public bool IsHighlighted { get; init; }

    /// <summary>The desk is drawn as a sized, rotated shape (T17g) instead of a dot/label marker.</summary>
    public bool IsShape => Position.HasShape;
}

public sealed record FloorPlanAreaShape(string Name, PlanRect Rect);
