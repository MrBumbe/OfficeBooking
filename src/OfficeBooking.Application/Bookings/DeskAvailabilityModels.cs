using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Bookings;

/// <summary>Status of a desk for one slot, as shown in the booking grid.</summary>
public enum DeskStatus
{
    /// <summary>No active booking overlaps the slot and the desk can be booked.</summary>
    Free,

    /// <summary>Someone else has an active booking that overlaps the slot.</summary>
    Booked,

    /// <summary>The signed-in user has an active booking on this desk that overlaps the slot.</summary>
    Mine,

    /// <summary>The desk is temporarily not bookable (admin switch).</summary>
    Unavailable,
}

/// <summary>Sites → buildings → floors that have at least one bookable-type desk (active locations only).</summary>
public sealed record BookingLocations(IReadOnlyList<SiteOption> Sites)
{
    public SiteOption? FindSite(Guid? id) => id is { } value ? Sites.FirstOrDefault(s => s.Id == value) : null;

    /// <summary>The site and building that contain floor <paramref name="floorId"/>, if it is in the tree.</summary>
    public (SiteOption Site, BuildingOption Building, FloorOption Floor)? FindFloor(Guid? floorId)
    {
        if (floorId is not { } id)
        {
            return null;
        }

        foreach (var site in Sites)
        {
            foreach (var building in site.Buildings)
            {
                if (building.Floors.FirstOrDefault(f => f.Id == id) is { } floor)
                {
                    return (site, building, floor);
                }
            }
        }

        return null;
    }
}

public sealed record SiteOption(Guid Id, string Name, string TimeZoneId, IReadOnlyList<BuildingOption> Buildings);

public sealed record BuildingOption(Guid Id, string Name, IReadOnlyList<FloorOption> Floors);

public sealed record FloorOption(Guid Id, string Name);

/// <summary>
/// What the user picked in the booking form; every part is optional – missing or not allowed parts are replaced by the
/// site policy's defaults (<see cref="DeskAvailabilityQueries"/>).
/// </summary>
/// <remarks>
/// <c>IgnoreBookingId</c> is a booking of the current user that is being rescheduled (T16): it neither blocks its desk
/// nor counts as an own overlapping or active booking, so the grid shows where it can be moved to. Other users' bookings
/// are never ignored.
/// </remarks>
public sealed record BookingSelection(
    DateOnly? Date = null,
    BookingSlot? Slot = null,
    TimeOnly? Start = null,
    TimeOnly? End = null,
    Guid? IgnoreBookingId = null);

/// <summary>What the booking form may offer on a site (from its effective policy, dates in site local time).</summary>
public sealed record BookingOptions(
    IReadOnlyList<BookingSlot> Slots,
    DateOnly Today,
    DateOnly LastDate,
    TimeOnly WorkdayStart,
    TimeOnly WorkdayEnd,
    TimeOnly HalfDaySplit,
    bool AllowWeekends,
    TimeSpan? MaxDuration);

/// <summary>Desk availability of one floor for one slot.</summary>
/// <remarks>
/// <c>ShowsBookedBy</c>: names of who booked are included (<see cref="DeskAvailability.BookedBy"/>).
/// <c>Request</c> is the slot actually shown (the selection with defaults applied); <c>StartLocal</c>/<c>EndLocal</c> are
/// its times in site local time (<c>null</c> when they cannot be resolved); <c>Violations</c> say why the user cannot book
/// the slot (policy; empty = bookable); <c>OwnOverlappingBooking</c> is the user's own active booking (any site) that
/// overlaps the slot.
/// </remarks>
public sealed record FloorAvailability(
    Guid SiteId,
    string SiteName,
    string TimeZoneId,
    Guid BuildingId,
    string BuildingName,
    Guid FloorId,
    string FloorName,
    BookingOptions Options,
    BookingRequest Request,
    DateTime? StartLocal,
    DateTime? EndLocal,
    IReadOnlyList<PolicyViolation> Violations,
    IReadOnlyList<AreaAvailability> Areas,
    OwnBookingInfo? OwnOverlappingBooking,
    bool ShowsBookedBy = false)
{
    /// <summary>True when free desks can be booked for this slot (policy allows it).</summary>
    public bool CanBook => Violations.Count == 0 && StartLocal is not null;

    /// <summary>The viewer manages the site and may book for colleagues and guests (T17m, ADR-048).</summary>
    public bool CanManage { get; init; }

    /// <summary>
    /// A manager may book this slot for someone else: only the viewer's own limits (quota, end of access) stand in the way
    /// of booking for themselves. The service checks the colleague's own limits on booking.
    /// </summary>
    public bool CanBookForOthers => CanManage && StartLocal is not null
        && Violations.All(v => v.Code is PolicyViolationCode.TooManyActiveBookings or PolicyViolationCode.AccessEnded);

    /// <summary>Free desks open the booking dialog (for oneself or – managers – for others).</summary>
    public bool CanBookAny => CanBook || CanBookForOthers;

    /// <summary>
    /// Name of the public holiday or site closure day on the shown date (T33, ADR-063), or <c>null</c>. A warning, not a
    /// block: booking it needs a confirmation.
    /// </summary>
    public string? Holiday { get; init; }

    /// <summary>Holidays and closure days in the bookable window (today … last date) by date – for the day arrows.</summary>
    public IReadOnlyDictionary<DateOnly, string> Holidays { get; init; } = new Dictionary<DateOnly, string>();

    public int DeskCount => Areas.Sum(a => a.Desks.Count);

    public int FreeCount => Areas.Sum(a => a.Desks.Count(d => d.Status == DeskStatus.Free));
}

public sealed record AreaAvailability(Guid Id, string Name, IReadOnlyList<DeskAvailability> Desks);

/// <summary>A desk tile. <c>BookedBy</c>: display name of who booked it – only when the site's privacy setting allows the
/// current user to see it (<see cref="BookedByVisibility"/>), else <c>null</c>.</summary>
public sealed record DeskAvailability(Guid Id, string Code, string? Name, DeskStatus Status, string? BookedBy = null)
{
    /// <summary>Names of the desk's active equipment tags in display order (T17f).</summary>
    public IReadOnlyList<string> Equipment { get; init; } = [];

    /// <summary>The desk's plain-text note (T17f), or <c>null</c>.</summary>
    public string? Note { get; init; }

    /// <summary>Code, plus the friendly name when the desk has one.</summary>
    public string Label => string.IsNullOrEmpty(Name) ? Code : $"{Code} ({Name})";
}

/// <summary>One of the user's own bookings, with times in its site's local time.</summary>
public sealed record OwnBookingInfo(Guid BookingId, string DeskCode, string SiteName, string FloorName, DateTime StartLocal, DateTime EndLocal);

/// <summary>Status of one desk on one day of the multi-day picker (T17p).</summary>
public enum DeskDayStatus
{
    /// <summary>The desk is free for the slot on this day and the policy allows booking it.</summary>
    Free,

    /// <summary>Someone else (or a guest) has the desk for an overlapping time.</summary>
    Booked,

    /// <summary>The signed-in user already has this desk for an overlapping time.</summary>
    Mine,

    /// <summary>The policy (or the end of the user's site access) does not allow the slot on this day.</summary>
    Closed,
}

/// <summary>
/// One day of the multi-day picker. <c>Note</c> says why a day is not free (policy message), <c>OwnDeskCode</c> is set
/// when the signed-in user already has another desk for an overlapping time that day (booking for oneself fails then;
/// booking for a colleague or guest does not). <c>Holiday</c> names a public holiday or site closure day (T33): the day
/// can still be picked, but booking it needs a confirmation.
/// </summary>
public sealed record DeskDay(DateOnly Date, DeskDayStatus Status, string? Note = null, string? OwnDeskCode = null, string? Holiday = null)
{
    public bool IsFree => Status == DeskDayStatus.Free;
}

/// <summary>
/// The days a desk can be booked on with the same slot (T17p): every day from today up to the last bookable day (at most
/// <see cref="DeskAvailabilityQueries.MaxPickerDays"/> days), weekends left out when the policy does not allow them.
/// </summary>
public sealed record DeskDays(Guid DeskId, string DeskCode, BookingRequest Request, IReadOnlyList<DeskDay> Days);
