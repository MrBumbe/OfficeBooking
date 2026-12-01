using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Admin.Users;

/// <summary>User list filter. <paramref name="Page"/> is 1-based; out-of-range pages are clamped.</summary>
/// <remarks>
/// <para><c>Text</c>: Matches username, display name or e-mail (case-insensitive, contains).</para>
/// </remarks>
public sealed record UserSearch(string? Text, bool IncludeInactive = false, int Page = 1);

/// <summary>One page of a list.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => TotalCount == 0 ? 1 : (TotalCount + PageSize - 1) / PageSize;
}

/// <summary>A row of the user list.</summary>
/// <remarks>
/// <para><c>SiteRoleCount</c>: Site role assignments (Site Admin / Site Manager / Power User) on sites in the viewer's scope.</para>
/// </remarks>
public sealed record UserListItem(
    Guid Id,
    string DomainUsername,
    string DisplayName,
    string? Email,
    bool IsActive,
    DateTimeOffset LastSeenAt,
    bool IsGlobalAdmin,
    int SiteRoleCount);

/// <summary>User detail page.</summary>
/// <remarks>
/// <para><c>GlobalAdminAssignmentId</c>: The user's Global Admin assignment, if any (AD-group admins are not listed here).</para>
/// <para><c>SiteRoles</c>: Site roles on sites the viewer administers.</para>
/// <para><c>HiddenSiteRoleCount</c>: Site roles on sites outside the viewer's scope (count only).</para>
/// <para><c>AssignableSites</c>: Sites on which the viewer may grant roles.</para>
/// <para><c>IsSelf</c>: The viewer is this user.</para>
/// </remarks>
public sealed record UserAdminDetails(
    Guid Id,
    string ObjectSid,
    string DomainUsername,
    string DisplayName,
    string? Email,
    string? DirectoryOffice,
    string? HomeSiteName,
    bool IsActive,
    DateTimeOffset? DeactivatedAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset DirectorySyncedAt,
    Guid? GlobalAdminAssignmentId,
    IReadOnlyList<UserSiteRole> SiteRoles,
    int HiddenSiteRoleCount,
    IReadOnlyList<SiteOption> AssignableSites,
    bool IsSelf);

/// <summary>A site role of a user.</summary>
public sealed record UserSiteRole(Guid AssignmentId, Guid SiteId, string SiteName, bool SiteIsActive, AppRole Role);

/// <summary>A site to pick in a form.</summary>
public sealed record SiteOption(Guid Id, string Name, bool IsActive);

/// <summary>Who administers and manages a site: users and AD groups.</summary>
public sealed record SiteAccessDetails(
    Guid SiteId,
    string SiteName,
    string SiteCode,
    bool SiteIsActive,
    IReadOnlyList<SiteAccessUser> Users,
    IReadOnlyList<GroupMappingItem> Groups);

/// <summary>A user's role on a site.</summary>
public sealed record SiteAccessUser(Guid AssignmentId, Guid UserId, string DomainUsername, string DisplayName, bool IsActive, AppRole Role);

/// <summary>An AD group mapped to a role in the GUI.</summary>
public sealed record GroupMappingItem(Guid Id, string GroupName, AppRole Role, Guid? SiteId, DateTimeOffset CreatedAt, string? CreatedBy);

/// <summary>Everything that makes people Global Admin.</summary>
/// <remarks>
/// <para><c>ConfigGroups</c>: Groups from server configuration (read-only in the GUI).</para>
/// <para><c>Groups</c>: Groups managed in the GUI.</para>
/// <para><c>Users</c>: Users with a Global Admin assignment.</para>
/// <para><c>BootstrapEntryCount</c>: Number of bootstrap entries in server configuration (names are not shown).</para>
/// </remarks>
public sealed record GlobalAdminOverview(
    IReadOnlyList<string> ConfigGroups,
    IReadOnlyList<GroupMappingItem> Groups,
    IReadOnlyList<GlobalAdminUser> Users,
    int BootstrapEntryCount);

/// <summary>A user with a Global Admin assignment.</summary>
public sealed record GlobalAdminUser(Guid AssignmentId, Guid UserId, string DomainUsername, string DisplayName, bool IsActive);

/// <summary>Result of adding a group mapping.</summary>
/// <remarks>
/// <para><c>VerifiedInDirectory</c>: <c>false</c> when the directory could not be reached to confirm the group exists.</para>
/// </remarks>
public sealed record GroupMappingAdded(Guid Id, bool VerifiedInDirectory);
