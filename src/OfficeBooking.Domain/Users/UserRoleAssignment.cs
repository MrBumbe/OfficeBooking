using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Users;

/// <summary>Grants a user an administrative role, scoped to a site for the site roles (<see cref="AppRoleExtensions.IsSiteRole"/>).</summary>
public sealed class UserRoleAssignment : AuditableEntity, IAudited
{
    private UserRoleAssignment()
    {
    }

    public Guid UserId { get; private set; }

    public AppRole Role { get; private set; }

    /// <summary>Site for the site roles; always <c>null</c> for <see cref="AppRole.GlobalAdmin"/>.</summary>
    public Guid? SiteId { get; private set; }

    public static UserRoleAssignment GrantSiteAdmin(Guid userId, Guid siteId) => GrantSiteRole(userId, AppRole.SiteAdmin, siteId);

    public static UserRoleAssignment GrantSiteManager(Guid userId, Guid siteId) => GrantSiteRole(userId, AppRole.SiteManager, siteId);

    public static UserRoleAssignment GrantPowerUser(Guid userId, Guid siteId) => GrantSiteRole(userId, AppRole.PowerUser, siteId);

    /// <summary>Grants <paramref name="role"/> (Site Admin, Site Manager or Power User) on <paramref name="siteId"/>.</summary>
    public static UserRoleAssignment GrantSiteRole(Guid userId, AppRole role, Guid siteId)
    {
        if (!role.IsSiteRole())
        {
            throw new DomainValidationException("Role.Invalid", $"{role} is not a site role.");
        }

        return new()
        {
            UserId = Guard.NotEmpty(userId, nameof(UserId)),
            Role = role,
            SiteId = Guard.NotEmpty(siteId, nameof(SiteId)),
        };
    }

    public static UserRoleAssignment GrantGlobalAdmin(Guid userId) => new()
    {
        UserId = Guard.NotEmpty(userId, nameof(UserId)),
        Role = AppRole.GlobalAdmin,
        SiteId = null,
    };
}
