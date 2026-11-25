using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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

    /// <summary>Member of a group in <see cref="AdminAccessOptions.GlobalAdminGroups"/>.</summary>
    DirectoryGroup = 2,

    /// <summary>Listed in <see cref="AdminAccessOptions.BootstrapGlobalAdmins"/> while no Global Admin is assigned.</summary>
    Bootstrap = 4,
}

/// <summary>Administrative roles of a user, resolved at sign-in and carried as claims.</summary>
/// <param name="GlobalAdmin">Sources that make the user Global Admin; <see cref="GlobalAdminGrant.None"/> otherwise.</param>
/// <param name="AdminSiteIds">Sites with a Site Admin assignment.</param>
public sealed record UserAccess(GlobalAdminGrant GlobalAdmin, IReadOnlyList<Guid> AdminSiteIds)
{
    /// <summary>Regular user (no admin role).</summary>
    public static readonly UserAccess None = new(GlobalAdminGrant.None, []);

    public bool IsGlobalAdmin => GlobalAdmin != GlobalAdminGrant.None;

    public bool IsSiteAdmin => AdminSiteIds.Count > 0;
}

/// <summary>Resolves the administrative roles of a provisioned user (ADR-007 / ADR-024).</summary>
public interface IUserAccessResolver
{
    Task<UserAccess> ResolveAsync(ProvisionedUser user, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IUserAccessResolver"/>
public sealed class UserAccessResolver(
    IAppDbContext db,
    IDirectoryService directory,
    IOptions<AdminAccessOptions> options,
    ILogger<UserAccessResolver> logger) : IUserAccessResolver
{
    public async Task<UserAccess> ResolveAsync(ProvisionedUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!user.IsActive)
        {
            return UserAccess.None;
        }

        using var scope = logger.BeginScope(new Dictionary<string, object> { ["Module"] = "Identity", ["Action"] = "ResolveRoles" });

        var assignments = await db.UserRoleAssignments.AsNoTracking()
            .Where(a => a.UserId == user.Id)
            .Select(a => new { a.Role, a.SiteId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var grant = GlobalAdminGrant.None;
        if (assignments.Any(a => a.Role == AppRole.GlobalAdmin))
        {
            grant |= GlobalAdminGrant.Assignment;
        }

        var siteIds = assignments
            .Where(a => a.Role == AppRole.SiteAdmin && a.SiteId is not null)
            .Select(a => a.SiteId!.Value)
            .Distinct()
            .ToList();

        var settings = options.Value;
        if (settings.GlobalAdminGroups.Any(g => !string.IsNullOrWhiteSpace(g)))
        {
            var groups = await directory.GetGroupNamesAsync(user.ObjectSid, cancellationToken).ConfigureAwait(false);
            if (IsMemberOfAny(groups, settings.GlobalAdminGroups))
            {
                grant |= GlobalAdminGrant.DirectoryGroup;
            }
        }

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

        return grant == GlobalAdminGrant.None && siteIds.Count == 0 ? UserAccess.None : new UserAccess(grant, siteIds);
    }

    /// <summary>
    /// Case-insensitive group match. Configured names may carry a domain prefix (<c>DOMAIN\group</c>); the directory
    /// returns plain sAMAccountNames.
    /// </summary>
    public static bool IsMemberOfAny(IEnumerable<string> memberOf, IEnumerable<string> configuredGroups)
    {
        ArgumentNullException.ThrowIfNull(memberOf);
        ArgumentNullException.ThrowIfNull(configuredGroups);

        var wanted = configuredGroups
            .Select(StripDomain)
            .Where(g => g.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return wanted.Count > 0 && memberOf.Any(g => wanted.Contains(StripDomain(g)));

        static string StripDomain(string name)
        {
            var trimmed = name.Trim();
            var separator = trimmed.LastIndexOf('\\');
            return separator >= 0 ? trimmed[(separator + 1)..] : trimmed;
        }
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
