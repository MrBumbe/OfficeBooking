using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Web.Security;

/// <summary>Authorization policy names (ARCHITECTURE §5).</summary>
public static class AppPolicies
{
    /// <summary>Provisioned user with the Global Admin role.</summary>
    public const string RequireGlobalAdmin = "RequireGlobalAdmin";

    /// <summary>
    /// Provisioned user who is Global Admin, or Site Admin / Site Manager / Power User / Group Manager of at least one site. Protects
    /// <c>/Admin</c>.
    /// </summary>
    public const string RequireAnyAdmin = "RequireAnyAdmin";

    /// <summary>
    /// Global Admin or Site Admin of at least one site (not Site Manager / Power User): users &amp; roles, booking
    /// policies, locations (ADR-053).
    /// </summary>
    public const string RequireSiteOrGlobalAdmin = "RequireSiteOrGlobalAdmin";
}

/// <summary>
/// Resource for <see cref="SiteAdminRequirement"/>: the site an operation affects. Build it from the site id stored in
/// the database for the entity being changed – never from a form or route value alone (SECURITY.md §3).
/// </summary>
public readonly record struct SiteResource(Guid SiteId);

/// <summary>
/// "May administer this site": Global Admin, or Site Admin of <see cref="SiteResource.SiteId"/>. Use with
/// <c>IAuthorizationService.AuthorizeAsync(User, new SiteResource(siteId), SiteAdminRequirement.Instance)</c>.
/// </summary>
public sealed class SiteAdminRequirement : IAuthorizationRequirement
{
    public static readonly SiteAdminRequirement Instance = new();

    private SiteAdminRequirement()
    {
    }
}

/// <summary>Evaluates <see cref="SiteAdminRequirement"/> from the role claims of the signed-in user.</summary>
public sealed class SiteAdminAuthorizationHandler : AuthorizationHandler<SiteAdminRequirement, SiteResource>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, SiteAdminRequirement requirement, SiteResource resource)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (resource.SiteId != Guid.Empty
            && context.User.GetUserId() is not null
            && new ClaimsAccessScope(context.User).CanAdministerSite(resource.SiteId))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary><see cref="IAccessScope"/> of a principal, read from the claims added at sign-in.</summary>
public sealed class ClaimsAccessScope : IAccessScope
{
    public ClaimsAccessScope(ClaimsPrincipal? principal)
    {
        // Only provisioned (active) users carry role claims; anything else has no admin rights.
        if (principal is null || principal.GetUserId() is null)
        {
            AdministeredSiteIds = new HashSet<Guid>();
            ManagedSiteIds = new HashSet<Guid>();
            PowerUserSiteIds = new HashSet<Guid>();
            BookingSites = new Dictionary<Guid, DateOnly?>();
            TeamMemberIds = new Dictionary<Guid, IReadOnlySet<Guid>>();
            return;
        }

        IsGlobalAdmin = principal.IsGlobalAdmin();
        AdministeredSiteIds = principal.GetAdminSiteIds();
        ManagedSiteIds = principal.GetManagedSiteIds().Except(AdministeredSiteIds).ToHashSet();
        PowerUserSiteIds = principal.GetPowerUserSiteIds().Except(AdministeredSiteIds).Except(ManagedSiteIds).ToHashSet();
        BookingSites = principal.GetBookingSites();
        TeamMemberIds = principal.GetTeamMemberIds();
    }

    /// <inheritdoc/>
    public IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> TeamMemberIds { get; }

    /// <inheritdoc/>
    public IReadOnlyDictionary<Guid, DateOnly?> BookingSites { get; }

    public bool IsGlobalAdmin { get; }

    public IReadOnlySet<Guid> AdministeredSiteIds { get; }

    public IReadOnlySet<Guid> ManagedSiteIds { get; }

    public IReadOnlySet<Guid> PowerUserSiteIds { get; }
}

/// <summary>Registration of roles, policies and <see cref="IAccessScope"/>.</summary>
public static class AuthorizationSetup
{
    public static IServiceCollection AddAppAuthorization(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<AdminAccessOptions>().Bind(configuration.GetSection(AdminAccessOptions.SectionName));
        services.AddSingleton<IAuthorizationHandler, SiteAdminAuthorizationHandler>();
        services.AddScoped<IAccessScope>(sp => new ClaimsAccessScope(sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.User));

        services.AddAuthorizationBuilder()
            .AddPolicy(AppPolicies.RequireGlobalAdmin, p => p
                .RequireAuthenticatedUser()
                .RequireClaim(AppClaimTypes.UserId)
                .RequireClaim(AppClaimTypes.Role, AppRoles.GlobalAdmin))
            .AddPolicy(AppPolicies.RequireAnyAdmin, p => p
                .RequireAuthenticatedUser()
                .RequireClaim(AppClaimTypes.UserId)
                .RequireClaim(AppClaimTypes.Role, AppRoles.GlobalAdmin, AppRoles.SiteAdmin, AppRoles.SiteManager, AppRoles.PowerUser, AppRoles.GroupManager))
            .AddPolicy(AppPolicies.RequireSiteOrGlobalAdmin, p => p
                .RequireAuthenticatedUser()
                .RequireClaim(AppClaimTypes.UserId)
                .RequireClaim(AppClaimTypes.Role, AppRoles.GlobalAdmin, AppRoles.SiteAdmin));

        return services;
    }
}
