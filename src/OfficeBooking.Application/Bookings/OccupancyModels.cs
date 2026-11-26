namespace OfficeBooking.Application.Bookings;

/// <summary>
/// Occupancy rules shared by the site summary and the floor view (T17): a desk counts towards the <em>capacity</em> when
/// it is bookable, or when it is not bookable but has a booking that day anyway; it is <em>occupied</em> when at least one
/// non-cancelled booking overlaps the site-local calendar day (a morning and an afternoon booking on one desk = one
/// occupied desk).
/// </summary>
public static class Occupancy
{
    /// <summary>Occupied share of the capacity in whole percent (0 when there is no capacity).</summary>
    public static int Percent(int occupied, int capacity) =>
        capacity <= 0 ? 0 : (int)Math.Round(100.0 * Math.Min(occupied, capacity) / capacity, MidpointRounding.AwayFromZero);

    /// <summary>
    /// UTC range of the site-local calendar day <paramref name="date"/>. A midnight that does not exist (DST jump at
    /// 00:00 in some zones) moves to the first valid local time after it.
    /// </summary>
    public static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) DayUtc(DateOnly date, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return (StartOf(date, zone), StartOf(date.AddDays(1), zone));
    }

    private static DateTimeOffset StartOf(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(15);
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}

/// <summary>Occupancy of every floor of a site on one site-local day.</summary>
public sealed record SiteOccupancy(
    Guid SiteId,
    string SiteName,
    string TimeZoneId,
    DateOnly Date,
    DateOnly Today,
    IReadOnlyList<FloorOccupancySummary> Floors)
{
    public int Capacity => Floors.Sum(f => f.Capacity);

    public int Occupied => Floors.Sum(f => f.Occupied);

    public int Percent => Occupancy.Percent(Occupied, Capacity);
}

/// <summary>One floor in the site summary. <c>Capacity</c>/<c>Occupied</c>: see <see cref="Occupancy"/>.</summary>
public sealed record FloorOccupancySummary(
    Guid BuildingId,
    string BuildingName,
    Guid FloorId,
    string FloorName,
    int Capacity,
    int Occupied)
{
    public int Percent => Occupancy.Percent(Occupied, Capacity);
}

/// <summary>
/// Who sits where on one floor on one site-local day. <c>ShowsBookedBy</c>: names of other users are included
/// (<see cref="BookedByVisibility"/>); own bookings are always marked.
/// </summary>
public sealed record FloorOccupancy(
    Guid SiteId,
    string SiteName,
    string TimeZoneId,
    Guid BuildingId,
    string BuildingName,
    Guid FloorId,
    string FloorName,
    DateOnly Date,
    bool ShowsBookedBy,
    IReadOnlyList<AreaOccupancy> Areas)
{
    public int Capacity => Areas.Sum(a => a.Capacity);

    public int Occupied => Areas.Sum(a => a.Occupied);

    public int Percent => Occupancy.Percent(Occupied, Capacity);
}

public sealed record AreaOccupancy(Guid Id, string Name, IReadOnlyList<DeskOccupancy> Desks)
{
    public int Capacity => Desks.Count(d => d.CountsTowardsCapacity);

    public int Occupied => Desks.Count(d => d.IsOccupied);

    public int Percent => Occupancy.Percent(Occupied, Capacity);
}

/// <summary>A desk and its bookings of the day (soonest first).</summary>
public sealed record DeskOccupancy(Guid Id, string Code, string? Name, bool IsBookable, IReadOnlyList<OccupancyBooking> Bookings)
{
    public bool IsOccupied => Bookings.Count > 0;

    public bool CountsTowardsCapacity => IsBookable || IsOccupied;

    /// <summary>Code, plus the friendly name when the desk has one.</summary>
    public string Label => string.IsNullOrEmpty(Name) ? Code : $"{Code} ({Name})";
}

/// <summary>
/// A booking in the occupancy view, times in site local time. <c>BookedBy</c> is <c>null</c> when the viewer may not see
/// who booked (privacy setting); <c>IsMine</c> marks the viewer's own booking. <c>Id</c> links site admins to its history (T19).
/// </summary>
public sealed record OccupancyBooking(Guid Id, DateTime StartLocal, DateTime EndLocal, bool IsMine, string? BookedBy);
