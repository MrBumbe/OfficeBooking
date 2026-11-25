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

    /// <summary>Authentication type of the identity carrying the app claims.</summary>
    public const string AuthenticationType = "OfficeBooking";
}

/// <summary>Values of <see cref="AppClaimTypes.Role"/>.</summary>
public static class AppRoles
{
    public const string GlobalAdmin = "GlobalAdmin";

    public const string SiteAdmin = "SiteAdmin";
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

    /// <summary>Global Admin or Site Admin of at least one site.</summary>
    public static bool IsAnyAdmin(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.IsGlobalAdmin() || principal.HasClaim(AppClaimTypes.Role, AppRoles.SiteAdmin);
    }

    /// <summary>Sites with a Site Admin assignment (does not include "all sites" for Global Admins).</summary>
    public static IReadOnlySet<Guid> GetAdminSiteIds(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var ids = new HashSet<Guid>();
        foreach (var claim in principal.FindAll(AppClaimTypes.AdminSite))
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
}
