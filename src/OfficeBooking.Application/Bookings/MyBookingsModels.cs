using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Bookings;

/// <summary>Tabs of the "My bookings" page.</summary>
public enum MyBookingsTab
{
    /// <summary>Active bookings that have not ended (incl. ongoing ones), soonest first.</summary>
    Upcoming,

    /// <summary>Everything else – ended, cancelled, completed, no-show – most recent first.</summary>
    History,
}

/// <summary>What a booking looks like to its owner.</summary>
public enum MyBookingState
{
    /// <summary>Active and not started yet.</summary>
    Upcoming,

    /// <summary>Active and started, not ended.</summary>
    InProgress,

    Cancelled,

    /// <summary>Ended normally (an active booking whose end has passed counts as completed too).</summary>
    Completed,

    NoShow,
}

/// <summary>One page of the user's own bookings plus the size of both tabs.</summary>
public sealed record MyBookingsList(
    MyBookingsTab Tab,
    IReadOnlyList<MyBookingItem> Items,
    int UpcomingCount,
    int HistoryCount,
    int Page,
    int PageSize)
{
    public int TotalCount => Tab == MyBookingsTab.Upcoming ? UpcomingCount : HistoryCount;

    public int PageCount => Math.Max(1, (TotalCount + PageSize - 1) / PageSize);
}

/// <summary>
/// One of the user's bookings with its location and times in the site's local time.
/// <c>CanChange</c> = the user may cancel or reschedule it now; otherwise <c>ChangeBlockedReason</c> says why (only for
/// active bookings that have not ended, e.g. the cancellation cutoff has passed).
/// </summary>
public sealed record MyBookingItem(
    Guid Id,
    Guid DeskId,
    string DeskCode,
    string? DeskName,
    string AreaName,
    Guid FloorId,
    string FloorName,
    string BuildingName,
    Guid SiteId,
    string SiteName,
    string TimeZoneId,
    DateTime StartLocal,
    DateTime EndLocal,
    MyBookingState State,
    DateTime? CancelledLocal,
    bool CancelledByOther,
    string RowVersion,
    bool CanChange,
    string? ChangeBlockedReason)
{
    /// <summary>Guest's name when this is a guest booking the user hosts (ADR-048); <c>null</c> otherwise.</summary>
    public string? GuestName { get; init; }

    /// <summary>Guest's company (optional).</summary>
    public string? GuestCompany { get; init; }

    /// <summary>
    /// Display name of the booking's owner when a manager looks at someone else's booking (T17n); <c>null</c> for the
    /// user's own bookings.
    /// </summary>
    public string? OwnerName { get; init; }

    /// <summary>Code, plus the friendly name when the desk has one.</summary>
    public string DeskLabel => string.IsNullOrEmpty(DeskName) ? DeskCode : $"{DeskCode} ({DeskName})";

    public bool IsActive => State is MyBookingState.Upcoming or MyBookingState.InProgress;
}

/// <summary>A booking to reschedule plus its current slot expressed as a booking request of its site's policy.</summary>
public sealed record MyBookingDetails(MyBookingItem Booking, BookingRequest CurrentRequest);
