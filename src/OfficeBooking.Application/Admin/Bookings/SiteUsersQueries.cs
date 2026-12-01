using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Admin.Bookings;

/// <summary>
/// Users who can book on a site (T17n, ADR-049) and how they reach it: an AD group with a booking access grant, an own
/// grant, or a role (Site Admin / Site Manager / Power User of the site, Global Admin – assigned or through a group). Read
/// only, for the site's Power Users, Site Managers, Site Admins and Global Admins.
/// </summary>
/// <remarks>
/// Only users who signed in once exist in the app, so group members are the directory's members matched against the
/// users table (by SID). Deactivated users and grants whose last day has passed are left out. When the directory cannot
/// answer for a group, the group is reported in <see cref="SiteUsersList.UnresolvedGroups"/> and users with upcoming
/// bookings on the site that no other source explains are listed as <see cref="SiteReachKind.Unverified"/>.
/// </remarks>
public interface ISiteUsersQueries
{
    /// <summary>One page (1-based, clamped) of the users matching <paramref name="search"/> (name or sign-in name).</summary>
    Task<AdminResult<SiteUsersList>> GetUsersAsync(Guid siteId, string? search = null, int page = 1, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISiteUsersQueries"/>
public sealed partial class SiteUsersQueries(
    IAppDbContext db,
    IAccessScope scope,
    IDirectoryService directory,
    IOptions<AdminAccessOptions> adminOptions,
    IClock clock,
    ILogger<SiteUsersQueries> logger) : ISiteUsersQueries
{
    public const int PageSize = 50;

    public async Task<AdminResult<SiteUsersList>> GetUsersAsync(
        Guid siteId, string? search = null, int page = 1, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation("Admin", "ViewSiteUsers", siteId);
        var site = await db.Sites.AsNoTracking()
            .Where(s => s.Id == siteId)
            .Select(s => new { s.Id, s.Name, s.TimeZoneId })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (site is null)
        {
            return AdminResult<SiteUsersList>.From(AdminResult.NotFound());
        }

        if (!scope.CanManageBookings(site.Id))
        {
            LogForbidden("ViewSiteUsers", site.Id);
            return AdminResult<SiteUsersList>.From(AdminResult.Forbidden());
        }

        var today = SiteReach.Today(site.TimeZoneId, clock.UtcNow);
        var sources = new Dictionary<Guid, List<SiteReachSource>>();
        void Add(Guid userId, SiteReachSource source)
        {
            if (!sources.TryGetValue(userId, out var list))
            {
                sources[userId] = list = [];
            }

            if (!list.Contains(source))
            {
                list.Add(source);
            }
        }

        // Own grants and directly assigned roles.
        var grants = await db.SiteAccessGrants.AsNoTracking()
            .Where(g => g.SiteId == site.Id && (g.LastDay == null || g.LastDay >= today))
            .Select(g => new { g.UserId, g.GroupName, g.LastDay })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var grant in grants.Where(g => g.UserId is not null))
        {
            Add(grant.UserId!.Value, new SiteReachSource(SiteReachKind.UserGrant, "Own access", grant.LastDay));
        }

        var roles = await db.UserRoleAssignments.AsNoTracking()
            .Where(a => a.SiteId == site.Id || a.Role == AppRole.GlobalAdmin)
            .Select(a => new { a.UserId, a.Role })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var role in roles)
        {
            Add(role.UserId, new SiteReachSource(SiteReachKind.Role, RoleLabel(role.Role)));
        }

        // Groups: booking access grants, role mappings of the site and Global Admin groups (GUI + configuration).
        var groupSources = grants
            .Where(g => g.GroupName is not null)
            .Select(g => (Group: g.GroupName!, Source: new SiteReachSource(SiteReachKind.Group, "Group " + g.GroupName, g.LastDay)))
            .ToList();
        var mappings = await db.RoleGroupMappings.AsNoTracking()
            .Where(m => m.SiteId == site.Id || m.Role == AppRole.GlobalAdmin)
            .Select(m => new { m.GroupName, m.Role })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        groupSources.AddRange(mappings.Select(m =>
            (m.GroupName, new SiteReachSource(SiteReachKind.Role, $"{RoleLabel(m.Role)} (group {m.GroupName})"))));
        groupSources.AddRange(adminOptions.Value.GlobalAdminGroups
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Select(g => (g, new SiteReachSource(SiteReachKind.Role, $"Global Admin (group {g})"))));

        var unresolved = new List<string>();
        foreach (var byGroup in groupSources.GroupBy(g => RoleGroupMapping.NormalizeGroupName(g.Group), StringComparer.Ordinal))
        {
            var members = await directory.GetGroupMemberSidsAsync(byGroup.First().Group, cancellationToken).ConfigureAwait(false);
            if (members is null)
            {
                unresolved.Add(byGroup.First().Group);
                continue;
            }

            if (members.Count == 0)
            {
                continue;
            }

            var sids = members.Select(s => s.ToUpperInvariant()).Distinct().ToList();
            var userIds = await db.Users.AsNoTracking()
                .Where(u => sids.Contains(u.ObjectSid))
                .Select(u => u.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var userId in userIds)
            {
                foreach (var (_, source) in byGroup)
                {
                    Add(userId, source);
                }
            }
        }

        var now = clock.UtcNow;
        var upcomingOnSite = db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatus.Active && b.EndUtc > now && b.GuestName == null)
            .Where(b => db.Desks.Any(d => d.Id == b.DeskId && d.SiteId == site.Id));
        if (unresolved.Count > 0)
        {
            LogGroupsUnresolved(unresolved.Count, site.Id);
            var booked = await upcomingOnSite.Select(b => b.UserId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var userId in booked.Where(id => !sources.ContainsKey(id)))
            {
                Add(userId, new SiteReachSource(SiteReachKind.Unverified, "Has bookings here – group membership not checked"));
            }
        }

        var ids = sources.Keys.ToList();
        var users = await db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.IsActive)
            .Select(u => new { u.Id, u.DisplayName, u.DomainUsername, u.NormalizedDomainUsername, u.LastSeenAt })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            var upper = term.ToUpperInvariant();
            users = [.. users.Where(u => u.NormalizedDomainUsername.Contains(upper, StringComparison.Ordinal)
                                         || u.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase))];
        }
        else
        {
            term = null;
        }

        var total = users.Count;
        var pageCount = Math.Max(1, (total + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 1, pageCount);
        var pageUsers = users
            .OrderBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.NormalizedDomainUsername, StringComparer.Ordinal)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToList();

        var pageIds = pageUsers.Select(u => u.Id).ToList();
        var counts = await upcomingOnSite
            .Where(b => pageIds.Contains(b.UserId))
            .GroupBy(b => b.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.UserId, g => g.Count, cancellationToken)
            .ConfigureAwait(false);

        var items = pageUsers
            .Select(u => new SiteUserItem(
                u.Id,
                u.DisplayName,
                u.DomainUsername,
                u.LastSeenAt,
                counts.GetValueOrDefault(u.Id),
                [.. sources[u.Id].OrderBy(s => s.Kind).ThenBy(s => s.Label, StringComparer.OrdinalIgnoreCase)]))
            .ToList();
        return AdminResult<SiteUsersList>.Ok(new SiteUsersList(site.Id, site.Name, term, items, total, page, PageSize, unresolved));
    }

    private static string RoleLabel(AppRole role) => role switch
    {
        AppRole.GlobalAdmin => "Global Admin",
        AppRole.SiteAdmin => "Site Admin",
        AppRole.SiteManager => "Site Manager",
        AppRole.PowerUser => "Power User",
        _ => role.ToString(),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Members of {GroupCount} groups with access to site {TargetSiteId} could not be read from the directory")]
    private partial void LogGroupsUnresolved(int groupCount, Guid targetSiteId);
}
