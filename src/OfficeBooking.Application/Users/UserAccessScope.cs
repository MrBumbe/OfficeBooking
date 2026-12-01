using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Application.Users;

/// <summary>
/// <see cref="IAccessScope"/> of a user resolved outside a request (<see cref="IUserAccessResolver"/>) – used by
/// background jobs that act for a specific user, such as the report e-mail (T30). Same rules as the claims-based scope of
/// the web app: the highest site role wins.
/// </summary>
public sealed class UserAccessScope : IAccessScope
{
    public UserAccessScope(UserAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        IsGlobalAdmin = access.IsGlobalAdmin;
        AdministeredSiteIds = access.AdminSiteIds.ToHashSet();
        ManagedSiteIds = access.ManagedSiteIds.Except(AdministeredSiteIds).ToHashSet();
        PowerUserSiteIds = access.PowerUserSiteIds.Except(AdministeredSiteIds).Except(ManagedSiteIds).ToHashSet();
        BookingSites = access.BookingSites;
        TeamMemberIds = access.TeamMemberIds;
    }

    public bool IsGlobalAdmin { get; }

    public IReadOnlySet<Guid> AdministeredSiteIds { get; }

    public IReadOnlySet<Guid> ManagedSiteIds { get; }

    public IReadOnlySet<Guid> PowerUserSiteIds { get; }

    public IReadOnlyDictionary<Guid, DateOnly?> BookingSites { get; }

    public IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> TeamMemberIds { get; }
}
