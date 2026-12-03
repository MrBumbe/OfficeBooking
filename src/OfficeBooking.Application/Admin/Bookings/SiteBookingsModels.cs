using OfficeBooking.Application.Bookings;

namespace OfficeBooking.Application.Admin.Bookings;

/// <summary>Status filter of the site bookings list.</summary>
public enum SiteBookingStatusFilter
{
    /// <summary>Bookings that are still active (upcoming, ongoing, or ended without being closed).</summary>
    Active,

    Cancelled,

    /// <summary>Every status.</summary>
    All,
}

/// <summary>
/// Filter of the site bookings list (T17n, ADR-049). Dates are site-local and inclusive; <c>null</c> = default
/// (today … today + <see cref="SiteBookingsQueries.DefaultDays"/>).
/// </summary>
/// <param name="SiteId">Site to list.</param>
/// <param name="From">First day.</param>
/// <param name="To">Last day.</param>
/// <param name="FloorId">Only this floor of the site.</param>
/// <param name="Status">Status filter.</param>
/// <param name="Search">Part of the person's name / sign-in name, or of a guest's name or company.</param>
/// <param name="UserId">Only bookings that belong to this user (own bookings and guests they host).</param>
/// <param name="Page">1-based page; out-of-range pages are clamped.</param>
/// <param name="HolidayOnly">
/// Only active, not yet ended bookings on the site's public holidays and closure days that nobody confirmed (T34).
/// </param>
public sealed record SiteBookingsFilter(
    Guid SiteId,
    DateOnly? From = null,
    DateOnly? To = null,
    Guid? FloorId = null,
    SiteBookingStatusFilter Status = SiteBookingStatusFilter.Active,
    string? Search = null,
    Guid? UserId = null,
    int Page = 1,
    bool HolidayOnly = false);

/// <summary>A floor of the site for the floor filter.</summary>
public sealed record SiteFloorOption(Guid Id, string Name, string BuildingName, bool IsActive);

/// <summary>One page of a site's bookings with the filter actually applied (defaults filled in).</summary>
public sealed record SiteBookingsList(
    Guid SiteId,
    string SiteName,
    string TimeZoneId,
    DateOnly Today,
    DateOnly From,
    DateOnly To,
    Guid? FloorId,
    SiteBookingStatusFilter Status,
    string? Search,
    Guid? UserId,
    string? UserName,
    IReadOnlyList<SiteFloorOption> Floors,
    IReadOnlyList<SiteBookingItem> Items,
    int TotalCount,
    int Page,
    int PageSize)
{
    public int PageCount => Math.Max(1, (TotalCount + PageSize - 1) / PageSize);

    /// <summary>
    /// Group Manager view (T27): only the bookings of the members of the user's teams and the guests the user hosts.
    /// </summary>
    public bool TeamOnly { get; init; }

    /// <summary>The list shows only unconfirmed bookings on holidays (<see cref="SiteBookingsFilter.HolidayOnly"/>).</summary>
    public bool HolidayOnly { get; init; }
}

/// <summary>
/// A booking on the site as a manager sees it: times in the site's local time, who it is for (user or guest), the host
/// and who made it. <c>CanChange</c> = active and not ended – managers are not bound by the cancellation cutoff.
/// </summary>
public sealed record SiteBookingItem(
    Guid Id,
    Guid DeskId,
    string DeskCode,
    string? DeskName,
    string AreaName,
    Guid FloorId,
    string FloorName,
    string BuildingName,
    DateTime StartLocal,
    DateTime EndLocal,
    MyBookingState State,
    Guid UserId,
    string UserName,
    bool UserIsActive,
    string? GuestName,
    string? GuestCompany,
    string? BookedBy,
    DateTime? CancelledLocal,
    string? CancelledBy,
    string RowVersion,
    bool CanChange)
{
    public string DeskLabel => string.IsNullOrEmpty(DeskName) ? DeskCode : $"{DeskCode} ({DeskName})";

    public bool IsGuest => GuestName is not null;

    /// <summary>Name of the public holiday or closure day the booking is on (T33/T34), or <c>null</c>.</summary>
    public string? HolidayName { get; init; }

    /// <summary>
    /// On a holiday, still changeable and nobody confirmed it (T34): flagged for the site's administrators, who can keep it.
    /// </summary>
    public bool HolidayUnconfirmed { get; init; }
}

/// <summary>How a user reaches a site for booking.</summary>
public enum SiteReachKind
{
    /// <summary>Member of an AD group with a booking access grant.</summary>
    Group,

    /// <summary>Own booking access grant.</summary>
    UserGrant,

    /// <summary>Site Admin / Site Manager / Power User of the site, or Global Admin (directly or through a group).</summary>
    Role,

    /// <summary>
    /// Has upcoming bookings on the site, but the directory could not be reached to check the group grants – shown so the
    /// list is not empty while AD is down.
    /// </summary>
    Unverified,
}

/// <summary>One way a user reaches the site; <c>LastDay</c> = last site-local day of a grant (<c>null</c> = until further notice).</summary>
public sealed record SiteReachSource(SiteReachKind Kind, string Label, DateOnly? LastDay = null);

/// <summary>A user who can book on the site.</summary>
public sealed record SiteUserItem(
    Guid Id,
    string DisplayName,
    string DomainUsername,
    DateTimeOffset LastSeenAt,
    int UpcomingBookings,
    IReadOnlyList<SiteReachSource> Sources)
{
    /// <summary>Names of the teams on the site the user is a member of (T27) – several are shown with a marker.</summary>
    public IReadOnlyList<string> Teams { get; init; } = [];
}

/// <summary>
/// One page of the users who can book on a site. <c>UnresolvedGroups</c> are groups whose members could not be read from
/// the directory (unavailable or unknown group) – their members are missing from the list.
/// </summary>
public sealed record SiteUsersList(
    Guid SiteId,
    string SiteName,
    string? Search,
    IReadOnlyList<SiteUserItem> Items,
    int TotalCount,
    int Page,
    int PageSize,
    IReadOnlyList<string> UnresolvedGroups)
{
    public int PageCount => Math.Max(1, (TotalCount + PageSize - 1) / PageSize);

    /// <summary>
    /// Group Manager view (T27): the members of the user's teams, also those without booking access of their own (empty
    /// <see cref="SiteUserItem.Sources"/>).
    /// </summary>
    public bool TeamOnly { get; init; }
}
