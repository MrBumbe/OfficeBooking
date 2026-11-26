using System.Globalization;
using System.Security.Claims;

namespace OfficeBooking.Web.Security;

/// <summary>Claim types added by <see cref="UserProvisioningClaimsTransformation"/>.</summary>
public static class AppClaimTypes
{
    /// <summary>Internal <c>users.id</c> (Guid). Present only for provisioned, active users.</summary>
    public const string UserId = "ob:user_id";

    public const string DisplayName = "ob:display_name";

    /// <summary>
    /// Administrative role (<see cref="AppRoles"/>). A custom claim type – not <c>ClaimTypes.Role</c> – so Windows group
    /// names can never be mistaken for application roles.
    /// </summary>
    public const string Role = "ob:role";

    /// <summary>Id of a site the user administers as Site Admin (one claim per site).</summary>
    public const string AdminSite = "ob:admin_site";

    /// <summary>Id of a site the user manages as Site Manager only (one claim per site, ADR-032).</summary>
    public const string ManagedSite = "ob:managed_site";

    /// <summary>Authentication type of the identity carrying the app claims.</summary>
    public const string AuthenticationType = "OfficeBooking";
}

/// <summary>Values of <see cref="AppClaimTypes.Role"/>.</summary>
public static class AppRoles
{
    public const string GlobalAdmin = "GlobalAdmin";

    public const string SiteAdmin = "SiteAdmin";

    public const string SiteManager = "SiteManager";
}

/// <summary>Highest administrative role of a user – decides which admin sections are shown.</summary>
public enum AdminLevel
{
    None = 0,
    SiteManager = 1,
    SiteAdmin = 2,
    GlobalAdmin = 3,
}

/// <summary>Convenience accessors for the signed-in user.</summary>
public static class ClaimsPrincipalExtensions
{
    public static Guid? GetUserId(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var value = principal.FindFirstValue(AppClaimTypes.UserId);
        return Guid.TryParse(value, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    /// <summary>Display name from the directory, falling back to <c>DOMAIN\name</c>.</summary>
    public static string? GetDisplayName(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.FindFirstValue(AppClaimTypes.DisplayName) ?? principal.Identity?.Name;
    }

    public static bool IsGlobalAdmin(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.HasClaim(AppClaimTypes.Role, AppRoles.GlobalAdmin);
    }

    /// <summary>Global Admin, or Site Admin / Site Manager of at least one site (may open the admin area).</summary>
    public static bool IsAnyAdmin(this ClaimsPrincipal principal) => principal.GetAdminLevel() != AdminLevel.None;

    /// <summary>Highest administrative role carried in the claims of a provisioned user.</summary>
    public static AdminLevel GetAdminLevel(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.GetUserId() is null)
        {
            return AdminLevel.None;
        }

        return principal.IsGlobalAdmin() ? AdminLevel.GlobalAdmin
            : principal.HasClaim(AppClaimTypes.Role, AppRoles.SiteAdmin) ? AdminLevel.SiteAdmin
            : principal.HasClaim(AppClaimTypes.Role, AppRoles.SiteManager) ? AdminLevel.SiteManager
            : AdminLevel.None;
    }

    /// <summary>Sites with a Site Admin assignment (does not include "all sites" for Global Admins).</summary>
    public static IReadOnlySet<Guid> GetAdminSiteIds(this ClaimsPrincipal principal) => SiteIds(principal, AppClaimTypes.AdminSite);

    /// <summary>Sites where the user is Site Manager only.</summary>
    public static IReadOnlySet<Guid> GetManagedSiteIds(this ClaimsPrincipal principal) => SiteIds(principal, AppClaimTypes.ManagedSite);

    private static HashSet<Guid> SiteIds(ClaimsPrincipal principal, string claimType)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var ids = new HashSet<Guid>();
        foreach (var claim in principal.FindAll(claimType))
        {
            if (Guid.TryParse(claim.Value, CultureInfo.InvariantCulture, out var id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary><c>true</c> when the request is authenticated through development impersonation.</summary>
    public static bool IsImpersonated(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.Identities.Any(i => i.IsAuthenticated && i.AuthenticationType == DevImpersonationDefaults.AuthenticationScheme);
    }

    /// <summary><c>true</c> when the request is authenticated through the temporary demo login (ADR-044).</summary>
    public static bool IsDemoLogin(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.Identities.Any(i => i.IsAuthenticated && i.AuthenticationType == DemoLoginDefaults.AuthenticationScheme);
    }
}
