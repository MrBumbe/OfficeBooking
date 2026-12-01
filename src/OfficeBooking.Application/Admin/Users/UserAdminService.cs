using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Admin.Users;

/// <summary>
/// Users and roles administration (T13, ADR-025 / ADR-032). Rules:
/// <list type="bullet">
/// <item>Global Admins and Site Admins open it; Site Managers and Power Users do not.</item>
/// <item>Site roles (Site Admin, Site Manager, Power User) of a site – for users and AD groups – are granted/revoked by Global Admins
/// and that site's Site Admins (site id read from the database). A user or group has at most one role per site:
/// granting the other role replaces it.</item>
/// <item>Global Admin (users and GUI groups), deactivating/reactivating users: Global Admins only. Removing the last
/// way to become Global Admin (no configuration group, no other GUI group, no other active assigned user) is refused;
/// nobody deactivates themselves.</item>
/// <item>Every change is audited (tracked EF changes) and invalidates the affected users' cached roles on this server.</item>
/// </list>
/// </summary>
public interface IUserAdminService
{
    Task<AdminResult<PagedResult<UserListItem>>> ListUsersAsync(UserSearch search, CancellationToken cancellationToken = default);

    Task<AdminResult<UserAdminDetails>> GetUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Re-reads display name, e-mail and office from the directory.</summary>
    Task<AdminResult> RefreshFromDirectoryAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Global Admin only. Deactivated users are denied access; their assignments are kept.</summary>
    Task<AdminResult> SetUserActiveAsync(Guid userId, bool active, CancellationToken cancellationToken = default);

    /// <summary>Global Admin only: grants or revokes the user's Global Admin assignment. Idempotent.</summary>
    Task<AdminResult> SetGlobalAdminAsync(Guid userId, bool grant, CancellationToken cancellationToken = default);

    /// <summary>Grants Site Admin, Site Manager or Power User on <paramref name="siteId"/> (replacing the user's other role there).</summary>
    Task<AdminResult> GrantSiteRoleAsync(Guid userId, Guid siteId, AppRole role, CancellationToken cancellationToken = default);

    /// <summary>Like <see cref="GrantSiteRoleAsync"/> for a user found by <c>DOMAIN\name</c> (must have signed in once).</summary>
    Task<AdminResult> GrantSiteRoleByUsernameAsync(Guid siteId, string? domainUsername, AppRole role, CancellationToken cancellationToken = default);

    /// <summary>Removes a role assignment (site role: Site Admin of that site; Global Admin: Global Admin).</summary>
    Task<AdminResult> RevokeAssignmentAsync(Guid assignmentId, CancellationToken cancellationToken = default);

    /// <summary>Users and AD groups with a role on the site (Site Admin of the site or Global Admin).</summary>
    Task<AdminResult<SiteAccessDetails>> GetSiteAccessAsync(Guid siteId, CancellationToken cancellationToken = default);

    /// <summary>Global Admin only: configuration groups, GUI groups and assigned users.</summary>
    Task<AdminResult<GlobalAdminOverview>> GetGlobalAdminsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Maps an AD group to <paramref name="role"/> (<paramref name="siteId"/> for the site roles, <c>null</c> for Global
    /// Admin). The group must exist in the directory when it can be reached.
    /// </summary>
    Task<AdminResult<GroupMappingAdded>> AddGroupMappingAsync(string? groupName, AppRole role, Guid? siteId, CancellationToken cancellationToken = default);

    Task<AdminResult> RemoveGroupMappingAsync(Guid mappingId, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IUserAdminService"/>
public sealed partial class UserAdminService(
    IAppDbContext db,
    IAccessScope scope,
    ICurrentActor actor,
    IDirectoryService directory,
    IUserAccessCache accessCache,
    IClock clock,
    IOptions<AdminAccessOptions> accessOptions,
    ILogger<UserAdminService> logger) : IUserAdminService
{
    public const int PageSize = 25;

    private const string Module = "Admin";

    private const string LastGlobalAdminMessage =
        "This would remove the last way to become Global Admin. Assign another Global Admin (user or AD group) first.";

    // ---- users ------------------------------------------------------------------------------------------------------

    public async Task<AdminResult<PagedResult<UserListItem>>> ListUsersAsync(UserSearch search, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (!scope.IsSiteOrGlobalAdmin())
        {
            LogForbidden("ListUsers", null);
            return AdminResult<PagedResult<UserListItem>>.From(AdminResult.Forbidden());
        }

        var users = db.Users.AsNoTracking();
        if (!search.IncludeInactive)
        {
            users = users.Where(u => u.IsActive);
        }

        var text = search.Text?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            var upper = text.ToUpperInvariant();
            var lower = text.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // ToLower() is translated to SQL (LOWER) – culture overloads are not.
            users = users.Where(u => u.NormalizedDomainUsername.Contains(upper)
                                     || u.DisplayName.ToLower().Contains(lower)
                                     || (u.Email != null && u.Email.ToLower().Contains(lower)));
#pragma warning restore CA1304, CA1311, CA1862
        }

        var total = await users.CountAsync(cancellationToken).ConfigureAwait(false);
        var pages = total == 0 ? 1 : (total + PageSize - 1) / PageSize;
        var page = Math.Clamp(search.Page, 1, pages);

        var visibleRoles = db.UserRoleAssignments.Where(a => a.SiteId != null).WhereAdministrable(scope, a => a.SiteId!.Value);
        var items = await users
            .OrderBy(u => u.DisplayName).ThenBy(u => u.NormalizedDomainUsername)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .Select(u => new UserListItem(
                u.Id, u.DomainUsername, u.DisplayName, u.Email, u.IsActive, u.LastSeenAt,
                db.UserRoleAssignments.Any(a => a.UserId == u.Id && a.Role == AppRole.GlobalAdmin),
                visibleRoles.Count(a => a.UserId == u.Id)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return AdminResult<PagedResult<UserListItem>>.Ok(new PagedResult<UserListItem>(items, page, PageSize, total));
    }

    public async Task<AdminResult<UserAdminDetails>> GetUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (!scope.IsSiteOrGlobalAdmin())
        {
            LogForbidden("ViewUser", null);
            return AdminResult<UserAdminDetails>.From(AdminResult.Forbidden());
        }

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminResult<UserAdminDetails>.From(AdminResult.NotFound());
        }

        var assignments = await (
                from a in db.UserRoleAssignments.AsNoTracking()
                where a.UserId == userId
                join s in db.Sites.AsNoTracking() on a.SiteId equals s.Id into sites
                from s in sites.DefaultIfEmpty()
                orderby s.Name
                select new { a.Id, a.Role, a.SiteId, SiteName = s == null ? null : s.Name, SiteIsActive = s != null && s.IsActive })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var siteRoles = assignments
            .Where(a => a.SiteId is not null)
            .Select(a => new UserSiteRole(a.Id, a.SiteId!.Value, a.SiteName ?? string.Empty, a.SiteIsActive, a.Role))
            .ToList();
        var visible = siteRoles.Where(r => scope.CanAdministerSite(r.SiteId)).ToList();

        var homeSiteName = user.HomeSiteId is null
            ? null
            : await db.Sites.AsNoTracking().Where(s => s.Id == user.HomeSiteId).Select(s => s.Name).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        var assignable = await db.Sites.AsNoTracking()
            .WhereAdministrable(scope, s => s.Id)
            .OrderBy(s => s.Name)
            .Select(s => new SiteOption(s.Id, s.Name, s.IsActive))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return AdminResult<UserAdminDetails>.Ok(new UserAdminDetails(
            user.Id, user.ObjectSid, user.DomainUsername, user.DisplayName, user.Email, user.AdOffice, homeSiteName,
            user.IsActive, user.DeactivatedAt, user.LastSeenAt, user.DirectorySyncedAt,
            assignments.FirstOrDefault(a => a.Role == AppRole.GlobalAdmin)?.Id,
            visible, siteRoles.Count - visible.Count, assignable, user.Id == actor.UserId));
    }

    public async Task<AdminResult> RefreshFromDirectoryAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "RefreshUser");
        if (!scope.IsSiteOrGlobalAdmin())
        {
            LogForbidden("RefreshUser", null);
            return AdminResult.Forbidden();
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminResult.NotFound();
        }

        var entry = await directory.FindBySidAsync(user.ObjectSid, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            LogDirectoryRefreshFailed(user.Id);
            return AdminResult.Invalid(string.Empty, "The user was not found in the directory, or the directory cannot be reached right now.");
        }

        user.UpdateFromDirectory(user.DomainUsername, entry.DisplayName, entry.Email, entry.Office, clock.UtcNow);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            accessCache.InvalidateUser(user.ObjectSid);
            LogUserRefreshed(user.Id);
        }

        return saved;
    }

    public async Task<AdminResult> SetUserActiveAsync(Guid userId, bool active, CancellationToken cancellationToken = default)
    {
        var action = active ? "ReactivateUser" : "DeactivateUser";
        using var _ = logger.BeginOperation(Module, action);
        if (!scope.IsGlobalAdmin)
        {
            LogForbidden(action, null);
            return AdminResult.Forbidden();
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminResult.NotFound();
        }

        if (user.IsActive == active)
        {
            return AdminResult.Ok();
        }

        if (!active)
        {
            if (user.Id == actor.UserId)
            {
                return Rejected(action, "You cannot deactivate yourself.");
            }

            var isAssignedGlobalAdmin = await db.UserRoleAssignments
                .AnyAsync(a => a.UserId == userId && a.Role == AppRole.GlobalAdmin, cancellationToken).ConfigureAwait(false);
            if (isAssignedGlobalAdmin && !await HasOtherGlobalAdminPathAsync(exceptUserId: userId, exceptMappingId: null, cancellationToken).ConfigureAwait(false))
            {
                return Rejected(action, LastGlobalAdminMessage);
            }

            user.Deactivate(clock.UtcNow);
        }
        else
        {
            user.Reactivate();
        }

        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            accessCache.InvalidateUser(user.ObjectSid);
            LogUserActiveChanged(user.Id, active);
        }

        return saved;
    }

    // ---- user role assignments ---------------------------------------------------------------------------------------

    public async Task<AdminResult> SetGlobalAdminAsync(Guid userId, bool grant, CancellationToken cancellationToken = default)
    {
        var action = grant ? "GrantGlobalAdmin" : "RevokeGlobalAdmin";
        using var _ = logger.BeginOperation(Module, action);
        if (!scope.IsGlobalAdmin)
        {
            LogForbidden(action, null);
            return AdminResult.Forbidden();
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminResult.NotFound();
        }

        var existing = await db.UserRoleAssignments
            .FirstOrDefaultAsync(a => a.UserId == userId && a.Role == AppRole.GlobalAdmin, cancellationToken).ConfigureAwait(false);
        if (grant)
        {
            if (existing is not null)
            {
                return AdminResult.Ok();
            }

            if (!user.IsActive)
            {
                return Rejected(action, "The user is deactivated. Reactivate the user first.");
            }

            db.UserRoleAssignments.Add(UserRoleAssignment.GrantGlobalAdmin(userId));
        }
        else
        {
            if (existing is null)
            {
                return AdminResult.Ok();
            }

            if (!await HasOtherGlobalAdminPathAsync(exceptUserId: userId, exceptMappingId: null, cancellationToken).ConfigureAwait(false))
            {
                return Rejected(action, LastGlobalAdminMessage);
            }

            db.UserRoleAssignments.Remove(existing);
        }

        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            accessCache.InvalidateUser(user.ObjectSid);
            LogRoleChanged(action, user.Id, AppRole.GlobalAdmin, null);
        }

        return saved;
    }

    public async Task<AdminResult> GrantSiteRoleAsync(Guid userId, Guid siteId, AppRole role, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "GrantSiteRole", siteId);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminResult.NotFound();
        }

        return await GrantSiteRoleAsync(user, siteId, role, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> GrantSiteRoleByUsernameAsync(Guid siteId, string? domainUsername, AppRole role, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "GrantSiteRole", siteId);
        if (string.IsNullOrWhiteSpace(domainUsername))
        {
            return AdminResult.Invalid("Username", "Enter the user's sign-in name (DOMAIN\\name).");
        }

        // Authorize before revealing whether the user exists.
        var siteCheck = await CheckSiteAsync(siteId, "GrantSiteRole", cancellationToken).ConfigureAwait(false);
        if (!siteCheck.Succeeded)
        {
            return siteCheck;
        }

        var normalized = User.NormalizeUsername(domainUsername);
        var user = await db.Users.FirstOrDefaultAsync(u => u.NormalizedDomainUsername == normalized, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            LogInvalid("Username.Unknown");
            return AdminResult.Invalid("Username", "No user with this sign-in name has used the app yet. They must sign in once, or use an AD group instead.");
        }

        return await GrantSiteRoleAsync(user, siteId, role, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> RevokeAssignmentAsync(Guid assignmentId, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "RevokeRole");
        var assignment = await db.UserRoleAssignments.FirstOrDefaultAsync(a => a.Id == assignmentId, cancellationToken).ConfigureAwait(false);
        if (assignment is null)
        {
            return AdminResult.NotFound();
        }

        if (assignment.Role == AppRole.GlobalAdmin)
        {
            return await SetGlobalAdminAsync(assignment.UserId, grant: false, cancellationToken).ConfigureAwait(false);
        }

        if (!scope.CanAdministerSite(assignment.SiteId!.Value))
        {
            LogForbidden("RevokeRole", assignment.SiteId);
            return AdminResult.Forbidden();
        }

        db.UserRoleAssignments.Remove(assignment);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            await InvalidateUserAsync(assignment.UserId, cancellationToken).ConfigureAwait(false);
            LogRoleChanged("RevokeRole", assignment.UserId, assignment.Role, assignment.SiteId);
        }

        return saved;
    }

    // ---- site access ---------------------------------------------------------------------------------------------------

    public async Task<AdminResult<SiteAccessDetails>> GetSiteAccessAsync(Guid siteId, CancellationToken cancellationToken = default)
    {
        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        if (site is null)
        {
            return AdminResult<SiteAccessDetails>.From(AdminResult.NotFound());
        }

        if (!scope.CanAdministerSite(site.Id))
        {
            LogForbidden("ViewSiteAccess", site.Id);
            return AdminResult<SiteAccessDetails>.From(AdminResult.Forbidden());
        }

        var users = await (
                from a in db.UserRoleAssignments.AsNoTracking()
                join u in db.Users.AsNoTracking() on a.UserId equals u.Id
                where a.SiteId == siteId
                orderby a.Role, u.DisplayName
                select new SiteAccessUser(a.Id, u.Id, u.DomainUsername, u.DisplayName, u.IsActive, a.Role))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var groups = await GroupMappings(m => m.SiteId == siteId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return AdminResult<SiteAccessDetails>.Ok(new SiteAccessDetails(site.Id, site.Name, site.Code, site.IsActive, users, groups));
    }

    public async Task<AdminResult<GlobalAdminOverview>> GetGlobalAdminsAsync(CancellationToken cancellationToken = default)
    {
        if (!scope.IsGlobalAdmin)
        {
            LogForbidden("ViewGlobalAdmins", null);
            return AdminResult<GlobalAdminOverview>.From(AdminResult.Forbidden());
        }

        var users = await (
                from a in db.UserRoleAssignments.AsNoTracking()
                join u in db.Users.AsNoTracking() on a.UserId equals u.Id
                where a.Role == AppRole.GlobalAdmin
                orderby u.DisplayName
                select new GlobalAdminUser(a.Id, u.Id, u.DomainUsername, u.DisplayName, u.IsActive))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var groups = await GroupMappings(m => m.Role == AppRole.GlobalAdmin).ToListAsync(cancellationToken).ConfigureAwait(false);
        var settings = accessOptions.Value;
        return AdminResult<GlobalAdminOverview>.Ok(new GlobalAdminOverview(
            ConfigGroups(),
            groups,
            users,
            settings.BootstrapGlobalAdmins.Count(u => !string.IsNullOrWhiteSpace(u))));
    }

    // ---- group mappings ------------------------------------------------------------------------------------------------

    public async Task<AdminResult<GroupMappingAdded>> AddGroupMappingAsync(string? groupName, AppRole role, Guid? siteId, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "AddGroupMapping", siteId);

        AdminResult access;
        if (role == AppRole.GlobalAdmin)
        {
            access = scope.IsGlobalAdmin ? AdminResult.Ok() : Forbidden("AddGroupMapping", null);
        }
        else if (role.IsSiteRole() && siteId is { } id)
        {
            access = await CheckSiteAsync(id, "AddGroupMapping", cancellationToken).ConfigureAwait(false);
        }
        else
        {
            access = AdminResult.Invalid("Role", "Choose a role.");
        }

        if (!access.Succeeded)
        {
            return AdminResult<GroupMappingAdded>.From(access);
        }

        RoleGroupMapping mapping;
        try
        {
            mapping = role == AppRole.GlobalAdmin
                ? RoleGroupMapping.ForGlobalAdmin(groupName!)
                : RoleGroupMapping.ForSite(groupName!, role, siteId!.Value);
        }
        catch (DomainValidationException ex)
        {
            LogInvalid(ex.Code);
            return AdminResult<GroupMappingAdded>.From(AdminResult.Invalid("GroupName", ex.Message));
        }

        var existing = await db.RoleGroupMappings
            .Where(m => m.NormalizedGroupName == mapping.NormalizedGroupName && m.SiteId == mapping.SiteId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (existing.Any(m => m.Role == role))
        {
            LogInvalid("GroupName.Duplicate");
            return AdminResult<GroupMappingAdded>.From(AdminResult.Invalid("GroupName", "This group already has this role."));
        }

        if (role == AppRole.GlobalAdmin && ConfigGroups().Any(g => RoleGroupMapping.NormalizeGroupName(g) == mapping.NormalizedGroupName))
        {
            LogInvalid("GroupName.Configured");
            return AdminResult<GroupMappingAdded>.From(AdminResult.Invalid("GroupName", "This group is already a Global Admin group in the server configuration."));
        }

        var exists = await directory.GroupExistsAsync(mapping.GroupName, cancellationToken).ConfigureAwait(false);
        if (exists == false)
        {
            LogInvalid("GroupName.NotInDirectory");
            return AdminResult<GroupMappingAdded>.From(AdminResult.Invalid("GroupName", "No security group with this name was found in Active Directory."));
        }

        // One role per group and site: a new site role replaces the previous one.
        db.RoleGroupMappings.RemoveRange(existing);
        db.RoleGroupMappings.Add(mapping);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<GroupMappingAdded>.From(saved);
        }

        accessCache.InvalidateAll();
        LogGroupMappingChanged("AddGroupMapping", mapping.GroupName, role, mapping.SiteId, exists == true);
        return AdminResult<GroupMappingAdded>.Ok(new GroupMappingAdded(mapping.Id, exists == true));
    }

    public async Task<AdminResult> RemoveGroupMappingAsync(Guid mappingId, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "RemoveGroupMapping");
        var mapping = await db.RoleGroupMappings.FirstOrDefaultAsync(m => m.Id == mappingId, cancellationToken).ConfigureAwait(false);
        if (mapping is null)
        {
            return AdminResult.NotFound();
        }

        if (mapping.Role == AppRole.GlobalAdmin)
        {
            if (!scope.IsGlobalAdmin)
            {
                return Forbidden("RemoveGroupMapping", null);
            }

            if (!await HasOtherGlobalAdminPathAsync(exceptUserId: null, exceptMappingId: mapping.Id, cancellationToken).ConfigureAwait(false))
            {
                return Rejected("RemoveGroupMapping", LastGlobalAdminMessage);
            }
        }
        else if (!scope.CanAdministerSite(mapping.SiteId!.Value))
        {
            return Forbidden("RemoveGroupMapping", mapping.SiteId);
        }

        db.RoleGroupMappings.Remove(mapping);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            accessCache.InvalidateAll();
            LogGroupMappingChanged("RemoveGroupMapping", mapping.GroupName, mapping.Role, mapping.SiteId, false);
        }

        return saved;
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    private async Task<AdminResult> GrantSiteRoleAsync(User user, Guid siteId, AppRole role, CancellationToken cancellationToken)
    {
        if (!role.IsSiteRole())
        {
            return AdminResult.Invalid("Role", "Choose Site admin, Site manager or Power user.");
        }

        var access = await CheckSiteAsync(siteId, "GrantSiteRole", cancellationToken).ConfigureAwait(false);
        if (!access.Succeeded)
        {
            return access;
        }

        if (!user.IsActive)
        {
            return Rejected("GrantSiteRole", "The user is deactivated. A Global Admin must reactivate the user first.");
        }

        var existing = await db.UserRoleAssignments
            .Where(a => a.UserId == user.Id && a.SiteId == siteId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (existing.Any(a => a.Role == role))
        {
            return Rejected("GrantSiteRole", "The user already has this role on this site.");
        }

        // One role per user and site: a new site role replaces the previous one.
        db.UserRoleAssignments.RemoveRange(existing);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteRole(user.Id, role, siteId));
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            accessCache.InvalidateUser(user.ObjectSid);
            LogRoleChanged("GrantSiteRole", user.Id, role, siteId);
        }

        return saved;
    }

    /// <summary>The site exists and the user is Site Admin of it (or Global Admin).</summary>
    private async Task<AdminResult> CheckSiteAsync(Guid siteId, string action, CancellationToken cancellationToken)
    {
        var exists = await db.Sites.AnyAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        if (!exists)
        {
            return AdminResult.NotFound();
        }

        return scope.CanAdministerSite(siteId) ? AdminResult.Ok() : Forbidden(action, siteId);
    }

    /// <summary>
    /// Whether someone can still become Global Admin without <paramref name="exceptUserId"/>'s assignment or the
    /// mapping <paramref name="exceptMappingId"/>: a configuration group, another GUI group or another active assigned
    /// user. (Bootstrap entries are not counted – they are a recovery tool, ADR-024.)
    /// </summary>
    private async Task<bool> HasOtherGlobalAdminPathAsync(Guid? exceptUserId, Guid? exceptMappingId, CancellationToken cancellationToken)
    {
        if (ConfigGroups().Count > 0)
        {
            return true;
        }

        if (await db.RoleGroupMappings.AnyAsync(m => m.Role == AppRole.GlobalAdmin && m.Id != exceptMappingId, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        return await db.UserRoleAssignments
            .AnyAsync(a => a.Role == AppRole.GlobalAdmin && a.UserId != exceptUserId && db.Users.Any(u => u.Id == a.UserId && u.IsActive), cancellationToken)
            .ConfigureAwait(false);
    }

    private List<string> ConfigGroups() =>
        [.. accessOptions.Value.GlobalAdminGroups.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim())];

    private IQueryable<GroupMappingItem> GroupMappings(System.Linq.Expressions.Expression<Func<RoleGroupMapping, bool>> filter) =>
        db.RoleGroupMappings.AsNoTracking()
            .Where(filter)
            .OrderBy(m => m.Role).ThenBy(m => m.NormalizedGroupName)
            .Select(m => new GroupMappingItem(m.Id, m.GroupName, m.Role, m.SiteId, m.CreatedAt, m.CreatedBy));

    private async Task InvalidateUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        var sid = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.ObjectSid).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (sid is not null)
        {
            accessCache.InvalidateUser(sid);
        }
    }

    private async Task<AdminResult> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AdminResult.Ok();
        }
        catch (DbUpdateConcurrencyException)
        {
            return AdminResult.Conflict();
        }
        catch (UniqueConstraintViolationException)
        {
            // Another admin granted the same role at the same moment.
            LogInvalid("Role.Duplicate");
            return AdminResult.Invalid(string.Empty, "This role was just granted by someone else. Reload the page.");
        }
    }

    private AdminResult Forbidden(string action, Guid? siteId)
    {
        LogForbidden(action, siteId);
        return AdminResult.Forbidden();
    }

    private AdminResult Rejected(string action, string message)
    {
        LogRejected(action, message);
        return AdminResult.Invalid(string.Empty, message);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{AdminAction}: user {TargetUserId}, role {Role}, site {TargetSiteId}")]
    private partial void LogRoleChanged(string adminAction, Guid targetUserId, AppRole role, Guid? targetSiteId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{AdminAction}: group {GroupName}, role {Role}, site {TargetSiteId} (verified in directory: {Verified})")]
    private partial void LogGroupMappingChanged(string adminAction, string groupName, AppRole role, Guid? targetSiteId, bool verified);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {TargetUserId} active set to {IsActive}")]
    private partial void LogUserActiveChanged(Guid targetUserId, bool isActive);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {TargetUserId} refreshed from the directory")]
    private partial void LogUserRefreshed(Guid targetUserId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Directory refresh of user {TargetUserId} failed: not found or directory unavailable")]
    private partial void LogDirectoryRefreshFailed(Guid targetUserId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid? targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} rejected: {Reason}")]
    private partial void LogRejected(string adminAction, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin input rejected: {ValidationCode}")]
    private partial void LogInvalid(string validationCode);
}
