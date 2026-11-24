namespace OfficeBooking.Domain.Users;

/// <summary>
/// Administrative roles stored in <c>user_role_assignments</c>. Every authenticated user implicitly has the
/// "User" role, so it is not stored.
/// </summary>
public enum AppRole
{
    /// <summary>Manages one site (assignment has a site id).</summary>
    SiteAdmin = 1,

    /// <summary>Manages all sites (assignment has no site id).</summary>
    GlobalAdmin = 2,
}
