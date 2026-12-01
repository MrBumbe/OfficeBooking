namespace OfficeBooking.Domain.Users;

/// <summary>
/// Administrative roles stored in <c>user_role_assignments</c> and <c>role_group_mappings</c>. Every authenticated user
/// implicitly has the "User" role, so it is not stored. One site role per user and site (ADR-032, ADR-053).
/// </summary>
public enum AppRole
{
    /// <summary>
    /// Manages one site: its settings, location hierarchy (buildings … desks, floor plans), booking policy, booking
    /// access and who administers/manages it (assignment has a site id).
    /// </summary>
    SiteAdmin = 1,

    /// <summary>Manages all sites (assignment has no site id).</summary>
    GlobalAdmin = 2,

    /// <summary>
    /// Per-site role (ADR-032, redefined in ADR-053): manages the site's bookings (for anyone and for guests), always
    /// sees who booked, uses the site bookings/people lists and the dashboard; from T27/T28 also teams and attendance.
    /// No location administration, settings, policy or roles (assignment has a site id).
    /// </summary>
    SiteManager = 3,

    /// <summary>
    /// Per-site role (ADR-053): like <see cref="SiteManager"/> for bookings, lists and the dashboard, but without
    /// attendance per person and team management (assignment has a site id).
    /// </summary>
    PowerUser = 4,
}

/// <summary>Helpers for <see cref="AppRole"/>.</summary>
public static class AppRoleExtensions
{
    /// <summary>Roles that are scoped to one site (need a site id).</summary>
    public static bool IsSiteRole(this AppRole role) => role is AppRole.SiteAdmin or AppRole.SiteManager or AppRole.PowerUser;
}
