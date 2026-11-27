using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Users;

/// <summary>
/// Lets the members of an AD security group, or one user, see and book a site (T17k, ADR-046). Sites are closed by
/// default: without a grant only the site's administrators and managers (and Global Admins) reach it. A grant is valid
/// until further notice (<see cref="LastDay"/> <c>null</c>) or through <see cref="LastDay"/> – a date in the site's time
/// zone: bookings on later days are not allowed through this grant, and once the day has passed it gives no access.
/// </summary>
public sealed class SiteAccessGrant : AuditableEntity, IAudited
{
    private SiteAccessGrant()
    {
    }

    public Guid SiteId { get; private set; }

    /// <summary>The user for a user grant; <c>null</c> for a group grant.</summary>
    public Guid? UserId { get; private set; }

    /// <summary>Group name as entered (sAMAccountName, optionally <c>DOMAIN\group</c>); <c>null</c> for a user grant.</summary>
    public string? GroupName { get; private set; }

    /// <summary>Upper-case group name without domain prefix (see <see cref="RoleGroupMapping.NormalizeGroupName"/>).</summary>
    public string? NormalizedGroupName { get; private set; }

    /// <summary>Last day (site-local, inclusive) the grant gives access; <c>null</c> = until further notice.</summary>
    public DateOnly? LastDay { get; private set; }

    public bool IsGroupGrant => NormalizedGroupName is not null;

    public static SiteAccessGrant ForUser(Guid siteId, Guid userId, DateOnly? lastDay = null) => new()
    {
        SiteId = Guard.NotEmpty(siteId, nameof(SiteId)),
        UserId = Guard.NotEmpty(userId, nameof(UserId)),
        LastDay = lastDay,
    };

    public static SiteAccessGrant ForGroup(Guid siteId, string groupName, DateOnly? lastDay = null)
    {
        var (name, normalized) = RoleGroupMapping.ValidateGroupName(groupName);
        return new()
        {
            SiteId = Guard.NotEmpty(siteId, nameof(SiteId)),
            GroupName = name,
            NormalizedGroupName = normalized,
            LastDay = lastDay,
        };
    }

    /// <summary>Until further notice (<c>null</c>) or through <paramref name="lastDay"/>.</summary>
    public void SetLastDay(DateOnly? lastDay) => LastDay = lastDay;

    /// <summary>Whether the grant gives access on the site-local date <paramref name="day"/>.</summary>
    public bool CoversDay(DateOnly day) => LastDay is null || day <= LastDay.Value;
}
