using OfficeBooking.Application.Bookings;

namespace OfficeBooking.Application.Admin.Dashboard;

/// <summary>Dashboard filter (T21). <c>SiteId</c> <c>null</c> = every active site in the user's scope.</summary>
/// <remarks>
/// <para><c>From</c>/<c>To</c>: Site-local dates (inclusive). Missing → the last <see cref="DashboardQueries.DefaultDays"/>
/// days up to today; swapped when reversed; shortened to <see cref="DashboardQueries.MaxDays"/> days.</para>
/// </remarks>
public sealed record DashboardFilter(Guid? SiteId = null, DateOnly? From = null, DateOnly? To = null);

/// <summary>
/// Key figures of a period for one site or all sites in scope (ADR-052). Counting rules: a booking belongs to the
/// period when it <em>starts</em> on one of its site-local days; occupancy follows <see cref="Occupancy"/> (ADR-036) per
/// site-local day, and averages only count days the site's booking policy allows (weekends only when allowed).
/// </summary>
/// <remarks>
/// <para><c>SiteId</c>: The selected site; <c>null</c> = all sites.</para>
/// <para><c>SiteName</c>: Name of the selected site.</para>
/// <para><c>SiteCount</c>: Number of sites the figures cover.</para>
/// <para><c>Today</c>: Today in the time zone of the selected (or first) site – for period shortcuts.</para>
/// <para><c>Bookings</c>: Bookings (not cancelled) starting in the period, incl. guest bookings.</para>
/// <para><c>CancelledBookings</c>: Cancelled bookings that would have started in the period.</para>
/// <para><c>GuestBookings</c>: Part of <c>Bookings</c> made for external guests.</para>
/// <para><c>ActiveUsers</c>: Distinct users with an own (non-guest) booking in the period.</para>
/// <para><c>AveragePercent</c>: Occupied desk-days / capacity desk-days over open days, in whole percent.</para>
/// <para><c>Peak</c>: The open day with the highest occupancy, or <c>null</c> without capacity.</para>
/// <para><c>Days</c>: Every day of the period (chart).</para>
/// <para><c>TopDesks</c>: Most used desks: most occupied days, then most bookings.</para>
/// <para><c>TopUsers</c>: Most active users: most bookings, then most days (guest bookings excluded).</para>
/// <para><c>Utilization</c>: One row per site (all sites) or per floor (one site).</para>
/// </remarks>
public sealed record DashboardReport(
    Guid? SiteId,
    string? SiteName,
    int SiteCount,
    DateOnly From,
    DateOnly To,
    DateOnly Today,
    int Bookings,
    int CancelledBookings,
    int GuestBookings,
    int ActiveUsers,
    int AveragePercent,
    DashboardDay? Peak,
    IReadOnlyList<DashboardDay> Days,
    IReadOnlyList<DashboardDesk> TopDesks,
    IReadOnlyList<DashboardUser> TopUsers,
    IReadOnlyList<DashboardUtilization> Utilization)
{
    /// <summary>Number of days in the period.</summary>
    public int DayCount => To.DayNumber - From.DayNumber + 1;

    /// <summary>
    /// Whether the viewer may see names in statistics – "most active users" (ADR-055): only with attendance rights
    /// (<c>CanSeeSiteAttendance</c>) on every covered site; Power Users see site-wide figures only (<c>TopUsers</c> empty).
    /// </summary>
    public bool UsersVisible { get; init; } = true;

    /// <summary>Whether the utilization rows are sites (all sites) rather than floors (one site).</summary>
    public bool UtilizationBySite => SiteId is null;
}

/// <summary>One day of the period, summed over the covered sites.</summary>
/// <remarks>
/// <para><c>IsOpen</c>: At least one covered site allows bookings that day (policy); closed days are left out of averages.</para>
/// </remarks>
public sealed record DashboardDay(DateOnly Date, int Bookings, int Occupied, int Capacity, bool IsOpen)
{
    public int Percent => Occupancy.Percent(Occupied, Capacity);
}

/// <summary>A desk in the "most used desks" list.</summary>
/// <remarks>
/// <para><c>Location</c>: "Site · Building · Floor" (site left out when one site is shown).</para>
/// <para><c>DaysUsed</c>: Days of the period with at least one booking on the desk.</para>
/// </remarks>
public sealed record DashboardDesk(Guid DeskId, string Code, string? Name, string Location, int DaysUsed, int Bookings);

/// <summary>A user in the "most active users" list (AD display name only, ADR-036).</summary>
/// <remarks>
/// <para><c>DaysBooked</c>: Distinct days the user had an own booking on.</para>
/// </remarks>
public sealed record DashboardUser(Guid UserId, string DisplayName, int Bookings, int DaysBooked);

/// <summary>Utilization of one site or floor over the period.</summary>
/// <remarks>
/// <para><c>Name</c>: Site name, or "Building · Floor".</para>
/// <para><c>Desks</c>: Current capacity: active bookable desks (ADR-036).</para>
/// <para><c>AveragePercent</c>: Average occupancy over the open days.</para>
/// <para><c>PeakPercent</c>: Highest occupancy of an open day.</para>
/// <para><c>IsActive</c>: Inactive sites/floors are shown only when they had bookings.</para>
/// </remarks>
public sealed record DashboardUtilization(Guid Id, string Name, bool IsActive, int Desks, int Bookings, int AveragePercent, int PeakPercent);
