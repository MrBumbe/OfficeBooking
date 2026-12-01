using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Users;

/// <summary>Why a user is Global Admin (several sources can apply at once).</summary>
[Flags]
public enum GlobalAdminGrant
{
    None = 0,

    /// <summary><c>user_role_assignments</c> row with role GlobalAdmin.</summary>
    Assignment = 1,

    /// <summary>Member of a group in <see cref="AdminAccessOptions.GlobalAdminGroups"/> (server configuration).</summary>
    DirectoryGroup = 2,

    /// <summary>Listed in <see cref="AdminAccessOptions.BootstrapGlobalAdmins"/> while no Global Admin is assigned.</summary>
    Bootstrap = 4,

    /// <summary>Member of a Global Admin group managed in the GUI (<c>role_group_mappings</c>).</summary>
    ManagedGroup = 8,
}

/// <summary>Administrative roles of a user, resolved at sign-in and carried as claims.</summary>
/// <param name="GlobalAdmin">Sources that make the user Global Admin; <see cref="GlobalAdminGrant.None"/> otherwise.</param>
/// <param name="AdminSiteIds">Sites the user administers as Site Admin (assignment or AD group).</param>
/// <param name="ManagedSiteIds">Sites where the user is Site Manager only (never one of <paramref name="AdminSiteIds"/>).</param>
public sealed record UserAccess(GlobalAdminGrant GlobalAdmin, IReadOnlyList<Guid> AdminSiteIds, IReadOnlyList<Guid> ManagedSiteIds)
{
    /// <summary>
    /// Sites where the user is Power User only (ADR-053) – never one of <see cref="AdminSiteIds"/> or
    /// <see cref="ManagedSiteIds"/> (the highest site role wins).
    /// </summary>
    public IReadOnlyList<Guid> PowerUserSiteIds { get; init; } = [];

    /// <summary>Regular user (no admin role).</summary>
    public static readonly UserAccess None = new(GlobalAdminGrant.None, [], []);

    public bool IsGlobalAdmin => GlobalAdmin != GlobalAdminGrant.None;

    public bool IsSiteAdmin => AdminSiteIds.Count > 0;

    public bool IsSiteManager => ManagedSiteIds.Count > 0;

    public bool IsPowerUser => PowerUserSiteIds.Count > 0;

    /// <summary>
    /// Group Manager (T27, ADR-053): per site where the user owns a team, the members of their teams on that site. A team
    /// ownership, not a site role – it combines with any site role.
    /// </summary>
    public IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> TeamMemberIds { get; init; } = new Dictionary<Guid, IReadOnlySet<Guid>>();

    public bool IsGroupManager => TeamMemberIds.Count > 0;

    /// <summary>
    /// Sites the user may see and book through access grants (T17k, ADR-046) with the last day (site-local, inclusive)
    /// the access lasts; <c>null</c> = until further notice. Sites where the user holds a site role are always reachable,
    /// whether listed here or not.
    /// </summary>
    public IReadOnlyDictionary<Guid, DateOnly?> BookingSites { get; init; } = new Dictionary<Guid, DateOnly?>();

    /// <summary>Merges grants of the same site: until further notice wins, otherwise the latest last day.</summary>
    public static Dictionary<Guid, DateOnly?> MergeGrants(IEnumerable<(Guid SiteId, DateOnly? LastDay)> grants)
    {
        ArgumentNullException.ThrowIfNull(grants);
        var sites = new Dictionary<Guid, DateOnly?>();
        foreach (var (siteId, lastDay) in grants)
        {
            if (!sites.TryGetValue(siteId, out var current))
            {
                sites[siteId] = lastDay;
            }
            else if (current is not null)
            {
                sites[siteId] = lastDay is null ? null : (lastDay > current ? lastDay : current);
            }
        }

        return sites;
    }
}

/// <summary>Resolves the administrative roles of a provisioned user (ADR-007 / ADR-024 / ADR-032).</summary>
public interface IUserAccessResolver
{
    Task<UserAccess> ResolveAsync(ProvisionedUser user, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IUserAccessResolver"/>
public sealed class UserAccessResolver(
    IAppDbContext db,
    IDirectoryService directory,
    IOptions<AdminAccessOptions> options,
    ITeamMembership teams,
    ILogger<UserAccessResolver> logger) : IUserAccessResolver
{
    public async Task<UserAccess> ResolveAsync(ProvisionedUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!user.IsActive)
        {
            return UserAccess.None;
        }

        using var scope = logger.BeginOperation("Identity", "ResolveRoles");

        var roles = await db.UserRoleAssignments.AsNoTracking()
            .Where(a => a.UserId == user.Id)
            .Select(a => new RoleGrant(a.Role, a.SiteId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var grant = GlobalAdminGrant.None;
        if (roles.Any(a => a.Role == AppRole.GlobalAdmin))
        {
            grant |= GlobalAdminGrant.Assignment;
        }

        // Group memberships are only fetched when some group grants a role (configuration or GUI mappings) - once per
        // cache period, so the extra directory call stays cheap.
        var settings = options.Value;
        var configGroups = settings.GlobalAdminGroups.Where(g => !string.IsNullOrWhiteSpace(g)).ToList();
        var mappings = await db.RoleGroupMappings.AsNoTracking()
            .Select(m => new { m.NormalizedGroupName, m.Role, m.SiteId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Site access grants (T17k): the user's own, plus those of groups below.
        var grants = await db.SiteAccessGrants.AsNoTracking()
            .Where(g => g.UserId == user.Id)
            .Select(g => new { g.SiteId, g.LastDay })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var bookingGrants = grants.Select(g => (g.SiteId, g.LastDay)).ToList();
        var groupGrants = await db.SiteAccessGrants.AsNoTracking()
            .Where(g => g.NormalizedGroupName != null)
            .Select(g => new { g.SiteId, g.LastDay, NormalizedGroupName = g.NormalizedGroupName! })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (configGroups.Count > 0 || mappings.Count > 0 || groupGrants.Count > 0)
        {
            var groups = await directory.GetGroupNamesAsync(user.ObjectSid, cancellationToken).ConfigureAwait(false);
            if (IsMemberOfAny(groups, configGroups))
            {
                grant |= GlobalAdminGrant.DirectoryGroup;
            }

            var memberOf = groups.Select(RoleGroupMapping.NormalizeGroupName).ToHashSet(StringComparer.Ordinal);
            foreach (var mapping in mappings.Where(m => memberOf.Contains(m.NormalizedGroupName)))
            {
                if (mapping.Role == AppRole.GlobalAdmin)
                {
                    grant |= GlobalAdminGrant.ManagedGroup;
                }
                else
                {
                    roles.Add(new RoleGrant(mapping.Role, mapping.SiteId));
                }
            }

            bookingGrants.AddRange(groupGrants.Where(g => memberOf.Contains(g.NormalizedGroupName)).Select(g => (g.SiteId, g.LastDay)));
        }

        var siteIds = SitesWith(roles, AppRole.SiteAdmin);
        var managedSiteIds = SitesWith(roles, AppRole.SiteManager).Except(siteIds).ToList();
        var powerUserSiteIds = SitesWith(roles, AppRole.PowerUser).Except(siteIds).Except(managedSiteIds).ToList();

        if (grant == GlobalAdminGrant.None && IsListed(user.DomainUsername, settings.BootstrapGlobalAdmins))
        {
            var anyAssignedGlobalAdmin = await db.UserRoleAssignments.AsNoTracking()
                .AnyAsync(a => a.Role == AppRole.GlobalAdmin && db.Users.Any(u => u.Id == a.UserId && u.IsActive), cancellationToken)
                .ConfigureAwait(false);
            if (anyAssignedGlobalAdmin)
            {
                logger.LogInformation(
                    "Bootstrap global admin {Username} ignored: a global admin is already assigned. Remove the entry from {Setting}",
                    user.DomainUsername, AdminAccessOptions.SectionName + ":" + nameof(AdminAccessOptions.BootstrapGlobalAdmins));
            }
            else
            {
                grant |= GlobalAdminGrant.Bootstrap;
                logger.LogWarning(
                    "User {Username} is global admin through the bootstrap list – assign a permanent global admin and remove the entry from {Setting}",
                    user.DomainUsername, AdminAccessOptions.SectionName + ":" + nameof(AdminAccessOptions.BootstrapGlobalAdmins));
            }
        }

        // Teams the user manages (T27): members per site, AD group members resolved through the directory.
        var managed = await teams.GetManagedTeamsAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var teamMemberIds = managed
            .GroupBy(t => t.SiteId)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.SelectMany(t => t.MemberUserIds).ToHashSet());

        return new UserAccess(grant, siteIds, managedSiteIds)
        {
            PowerUserSiteIds = powerUserSiteIds,
            BookingSites = UserAccess.MergeGrants(bookingGrants),
            TeamMemberIds = teamMemberIds,
        };
    }

    private static List<Guid> SitesWith(IEnumerable<RoleGrant> roles, AppRole role) =>
        [.. roles.Where(r => r.Role == role && r.SiteId is not null).Select(r => r.SiteId!.Value).Distinct()];

    /// <summary>
    /// Case-insensitive group match. Configured names may carry a domain prefix (<c>DOMAIN\group</c>); the directory
    /// returns plain sAMAccountNames.
    /// </summary>
    public static bool IsMemberOfAny(IEnumerable<string> memberOf, IEnumerable<string> configuredGroups)
    {
        ArgumentNullException.ThrowIfNull(memberOf);
        ArgumentNullException.ThrowIfNull(configuredGroups);

        var wanted = configuredGroups
            .Select(RoleGroupMapping.NormalizeGroupName)
            .Where(g => g.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
        return wanted.Count > 0 && memberOf.Any(g => wanted.Contains(RoleGroupMapping.NormalizeGroupName(g)));
    }

    /// <summary>Case-insensitive <c>DOMAIN\name</c> match against a configured list.</summary>
    public static bool IsListed(string domainUsername, IEnumerable<string> configuredUsers)
    {
        ArgumentNullException.ThrowIfNull(domainUsername);
        ArgumentNullException.ThrowIfNull(configuredUsers);

        var normalized = User.NormalizeUsername(domainUsername);
        return configuredUsers.Any(u => !string.IsNullOrWhiteSpace(u) && User.NormalizeUsername(u) == normalized);
    }
}

/// <summary>A role from an assignment or a group mapping.</summary>
internal sealed record RoleGrant(AppRole Role, Guid? SiteId);
