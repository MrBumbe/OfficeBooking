using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Users;

/// <summary>Grants a user an administrative role, scoped to a site for <see cref="AppRole.SiteAdmin"/>.</summary>
public sealed class UserRoleAssignment : AuditableEntity, IAudited
{
    private UserRoleAssignment()
    {
    }

    public Guid UserId { get; private set; }

    public AppRole Role { get; private set; }

    /// <summary>Site for <see cref="AppRole.SiteAdmin"/>; always <c>null</c> for <see cref="AppRole.GlobalAdmin"/>.</summary>
    public Guid? SiteId { get; private set; }

    public static UserRoleAssignment GrantSiteAdmin(Guid userId, Guid siteId) => new()
    {
        UserId = Guard.NotEmpty(userId, nameof(UserId)),
        Role = AppRole.SiteAdmin,
        SiteId = Guard.NotEmpty(siteId, nameof(SiteId)),
    };

    public static UserRoleAssignment GrantGlobalAdmin(Guid userId) => new()
    {
        UserId = Guard.NotEmpty(userId, nameof(UserId)),
        Role = AppRole.GlobalAdmin,
        SiteId = null,
    };
}
