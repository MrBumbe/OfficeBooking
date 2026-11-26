namespace OfficeBooking.Domain.Users;

/// <summary>
/// Administrative roles stored in <c>user_role_assignments</c> and <c>role_group_mappings</c>. Every authenticated user
/// implicitly has the "User" role, so it is not stored.
/// </summary>
public enum AppRole
{
    /// <summary>
    /// Manages one site: its settings, location hierarchy, booking policy and who administers/manages it
    /// (assignment has a site id).
    /// </summary>
    SiteAdmin = 1,

    /// <summary>Manages all sites (assignment has no site id).</summary>
    GlobalAdmin = 2,

    /// <summary>
    /// Narrower per-site role (ADR-032): manages the site's buildings, floors, areas and desks and (from T14/T16) other
    /// people's bookings – not the site's settings, booking policy or administrators (assignment has a site id).
    /// </summary>
    SiteManager = 3,
}

/// <summary>Helpers for <see cref="AppRole"/>.</summary>
public static class AppRoleExtensions
{
    /// <summary>Roles that are scoped to one site (need a site id).</summary>
    public static bool IsSiteRole(this AppRole role) => role is AppRole.SiteAdmin or AppRole.SiteManager;
}
