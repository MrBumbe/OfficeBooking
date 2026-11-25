using System.Globalization;
using System.Security.Claims;

namespace OfficeBooking.Web.Security;

/// <summary>Claim types added by <see cref="UserProvisioningClaimsTransformation"/>.</summary>
public static class AppClaimTypes
{
    /// <summary>Internal <c>users.id</c> (Guid). Present only for provisioned, active users.</summary>
    public const string UserId = "ob:user_id";

    public const string DisplayName = "ob:display_name";

    /// <summary>Authentication type of the identity carrying the app claims.</summary>
    public const string AuthenticationType = "OfficeBooking";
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

    /// <summary><c>true</c> when the request is authenticated through development impersonation.</summary>
    public static bool IsImpersonated(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.Identities.Any(i => i.IsAuthenticated && i.AuthenticationType == DevImpersonationDefaults.AuthenticationScheme);
    }
}
