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

    /// <summary>Id of a site where the user is Power User only (one claim per site, ADR-053).</summary>
    public const string PowerUserSite = "ob:power_user_site";

    /// <summary>Id of a site where the user owns at least one team as Group Manager (T27, ADR-053).</summary>
    public const string TeamSite = "ob:team_site";

    /// <summary>A member of the user's teams: <c>siteId|userId</c> (one claim per site and member, T27).</summary>
    public const string TeamMember = "ob:team_member";

    /// <summary>
    /// Site the user may book through an access grant (T17k): <c>siteId</c> or <c>siteId|yyyy-MM-dd</c> with the last day.
    /// </summary>
    public const string BookingSite = "ob:booking_site";

    /// <summary>Authentication type of the identity carrying the app claims.</summary>
    public const string AuthenticationType = "OfficeBooking";
}

/// <summary>Values of <see cref="AppClaimTypes.Role"/>.</summary>
public static class AppRoles
{
    public const string GlobalAdmin = "GlobalAdmin";

    public const string SiteAdmin = "SiteAdmin";

    public const string SiteManager = "SiteManager";

    public const string PowerUser = "PowerUser";

    /// <summary>Owns at least one team (T27) – a team ownership, carried as a role so the admin area opens.</summary>
    public const string GroupManager = "GroupManager";
}

/// <summary>Highest administrative role of a user – decides which admin sections are shown.</summary>
public enum AdminLevel
{
    None = 0,
    GroupManager = 1,
    PowerUser = 2,
    SiteManager = 3,
    SiteAdmin = 4,
    GlobalAdmin = 5,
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

    /// <summary>Global Admin, or Site Admin / Site Manager / Power User / Group Manager of at least one site (may open the admin area).</summary>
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
            : principal.HasClaim(AppClaimTypes.Role, AppRoles.PowerUser) ? AdminLevel.PowerUser
            : principal.HasClaim(AppClaimTypes.Role, AppRoles.GroupManager) ? AdminLevel.GroupManager
            : AdminLevel.None;
    }

    /// <summary>Sites with a Site Admin assignment (does not include "all sites" for Global Admins).</summary>
    public static IReadOnlySet<Guid> GetAdminSiteIds(this ClaimsPrincipal principal) => SiteIds(principal, AppClaimTypes.AdminSite);

    /// <summary>Sites where the user is Site Manager only.</summary>
    public static IReadOnlySet<Guid> GetManagedSiteIds(this ClaimsPrincipal principal) => SiteIds(principal, AppClaimTypes.ManagedSite);

    /// <summary>Sites where the user is Power User only.</summary>
    public static IReadOnlySet<Guid> GetPowerUserSiteIds(this ClaimsPrincipal principal) => SiteIds(principal, AppClaimTypes.PowerUserSite);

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

    /// <summary>Team members of a Group Manager per site (T27, ADR-053).</summary>
    public static IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> GetTeamMemberIds(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var sites = new Dictionary<Guid, HashSet<Guid>>();
        foreach (var siteId in SiteIds(principal, AppClaimTypes.TeamSite))
        {
            sites[siteId] = [];
        }

        foreach (var claim in principal.FindAll(AppClaimTypes.TeamMember))
        {
            var separator = claim.Value.IndexOf('|', StringComparison.Ordinal);
            if (separator > 0
                && Guid.TryParse(claim.Value.AsSpan(0, separator), CultureInfo.InvariantCulture, out var siteId)
                && Guid.TryParse(claim.Value.AsSpan(separator + 1), CultureInfo.InvariantCulture, out var userId)
                && sites.TryGetValue(siteId, out var members))
            {
                members.Add(userId);
            }
        }

        return sites.ToDictionary(s => s.Key, s => (IReadOnlySet<Guid>)s.Value);
    }

    /// <summary>Claim value of a team member (<see cref="AppClaimTypes.TeamMember"/>).</summary>
    public static string TeamMemberValue(Guid siteId, Guid userId) =>
        siteId.ToString("D", CultureInfo.InvariantCulture) + "|" + userId.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>Claim value of a booking-site grant (<see cref="AppClaimTypes.BookingSite"/>).</summary>
    public static string BookingSiteValue(Guid siteId, DateOnly? lastDay) =>
        siteId.ToString("D", CultureInfo.InvariantCulture)
        + (lastDay is { } day ? "|" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty);

    /// <summary>Sites the user may book through access grants, with the last day (<c>null</c> = until further notice).</summary>
    public static IReadOnlyDictionary<Guid, DateOnly?> GetBookingSites(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var sites = new Dictionary<Guid, DateOnly?>();
        foreach (var claim in principal.FindAll(AppClaimTypes.BookingSite))
        {
            var parts = claim.Value.Split('|');
            if (!Guid.TryParse(parts[0], CultureInfo.InvariantCulture, out var id))
            {
                continue;
            }

            DateOnly? lastDay = null;
            if (parts.Length > 1)
            {
                if (!DateOnly.TryParseExact(parts[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                {
                    continue;
                }

                lastDay = day;
            }

            sites[id] = lastDay;
        }

        return sites;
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
