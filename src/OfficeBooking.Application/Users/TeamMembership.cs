using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Users;

/// <summary>A team with its members resolved to users (T27, ADR-053).</summary>
/// <param name="Id">Team id.</param>
/// <param name="SiteId">The team's site.</param>
/// <param name="Name">Optional team name.</param>
/// <param name="ManagerUserId">The Group Manager.</param>
/// <param name="ManagerName">The Group Manager's display name.</param>
/// <param name="MemberUserIds">Active users in the team: direct members plus members of its AD groups who signed in once.</param>
/// <param name="UnresolvedGroups">AD groups of the team the directory could not answer for (their members are missing).</param>
public sealed record ResolvedTeam(
    Guid Id,
    Guid SiteId,
    string? Name,
    Guid ManagerUserId,
    string ManagerName,
    IReadOnlySet<Guid> MemberUserIds,
    IReadOnlyList<string> UnresolvedGroups)
{
    public string DisplayName => Team.DisplayName(Name, ManagerName);
}

/// <summary>
/// Resolves who is in which team (T27, ADR-053): direct user members and the members of the teams' AD groups (from the
/// directory, matched against the users table by SID – only users who signed in once count). Deactivated users are left
/// out. No caching of its own: the Group Manager's teams are cached with the roles (<see cref="UserAccess.TeamMemberIds"/>).
/// </summary>
public interface ITeamMembership
{
    /// <summary>All teams of a site.</summary>
    Task<IReadOnlyList<ResolvedTeam>> GetSiteTeamsAsync(Guid siteId, CancellationToken cancellationToken = default);

    /// <summary>The teams a user manages as Group Manager, on every site.</summary>
    Task<IReadOnlyList<ResolvedTeam>> GetManagedTeamsAsync(Guid managerUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The teams a user is a member of (directly or through one of <paramref name="userGroups"/>), on every site; the
    /// members of the returned teams are not resolved (<see cref="ResolvedTeam.MemberUserIds"/> is empty).
    /// </summary>
    Task<IReadOnlyList<ResolvedTeam>> GetTeamsOfUserAsync(Guid userId, IEnumerable<string> userGroups, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ITeamMembership"/>
public sealed class TeamMembership(IAppDbContext db, IDirectoryService directory) : ITeamMembership
{
    public Task<IReadOnlyList<ResolvedTeam>> GetSiteTeamsAsync(Guid siteId, CancellationToken cancellationToken = default) =>
        ResolveAsync(db.Teams.Where(t => t.SiteId == siteId), cancellationToken);

    public Task<IReadOnlyList<ResolvedTeam>> GetManagedTeamsAsync(Guid managerUserId, CancellationToken cancellationToken = default) =>
        ResolveAsync(db.Teams.Where(t => t.ManagerUserId == managerUserId), cancellationToken);

    public async Task<IReadOnlyList<ResolvedTeam>> GetTeamsOfUserAsync(
        Guid userId, IEnumerable<string> userGroups, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userGroups);
        var groups = userGroups.Select(RoleGroupMapping.NormalizeGroupName).Distinct(StringComparer.Ordinal).ToList();
        var teams = await LoadTeamsAsync(
                db.Teams.Where(t => db.TeamMembers.Any(m => m.TeamId == t.Id
                    && (m.UserId == userId || (m.NormalizedGroupName != null && groups.Contains(m.NormalizedGroupName))))),
                cancellationToken)
            .ConfigureAwait(false);
        return [.. teams.Select(t => t.ToResolved(new HashSet<Guid>(), []))];
    }

    private async Task<IReadOnlyList<ResolvedTeam>> ResolveAsync(IQueryable<Team> query, CancellationToken cancellationToken)
    {
        var teams = await LoadTeamsAsync(query, cancellationToken).ConfigureAwait(false);
        if (teams.Count == 0)
        {
            return [];
        }

        var teamIds = teams.Select(t => t.Id).ToList();
        var members = await db.TeamMembers.AsNoTracking()
            .Where(m => teamIds.Contains(m.TeamId))
            .Select(m => new { m.TeamId, m.UserId, m.GroupName, m.NormalizedGroupName })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Each group is asked once, however many teams it is in.
        var groupMembers = new Dictionary<string, IReadOnlyList<Guid>?>(StringComparer.Ordinal);
        foreach (var group in members.Where(m => m.NormalizedGroupName is not null).GroupBy(m => m.NormalizedGroupName!, StringComparer.Ordinal))
        {
            groupMembers[group.Key] = await GroupUserIdsAsync(group.First().GroupName!, cancellationToken).ConfigureAwait(false);
        }

        var directIds = members.Where(m => m.UserId is not null).Select(m => m.UserId!.Value).Distinct().ToList();
        var activeDirect = await db.Users.AsNoTracking()
            .Where(u => directIds.Contains(u.Id) && u.IsActive)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var active = activeDirect.ToHashSet();

        return [.. teams.Select(team =>
        {
            var ids = new HashSet<Guid>();
            var unresolved = new List<string>();
            foreach (var member in members.Where(m => m.TeamId == team.Id))
            {
                if (member.UserId is { } id)
                {
                    if (active.Contains(id))
                    {
                        ids.Add(id);
                    }
                }
                else if (groupMembers[member.NormalizedGroupName!] is { } fromGroup)
                {
                    ids.UnionWith(fromGroup);
                }
                else
                {
                    unresolved.Add(member.GroupName!);
                }
            }

            return team.ToResolved(ids, unresolved);
        })];
    }

    /// <summary>Active users in an AD group; <c>null</c> when the directory cannot answer (unknown group or unavailable).</summary>
    private async Task<IReadOnlyList<Guid>?> GroupUserIdsAsync(string groupName, CancellationToken cancellationToken)
    {
        var sids = await directory.GetGroupMemberSidsAsync(groupName, cancellationToken).ConfigureAwait(false);
        if (sids is null)
        {
            return null;
        }

        if (sids.Count == 0)
        {
            return [];
        }

        var upper = sids.Select(s => s.ToUpperInvariant()).Distinct().ToList();
        return await db.Users.AsNoTracking()
            .Where(u => upper.Contains(u.ObjectSid) && u.IsActive)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private Task<List<TeamRow>> LoadTeamsAsync(IQueryable<Team> query, CancellationToken cancellationToken) =>
        (from t in query.AsNoTracking()
         join u in db.Users on t.ManagerUserId equals u.Id
         select new TeamRow(t.Id, t.SiteId, t.Name, t.ManagerUserId, u.DisplayName))
        .ToListAsync(cancellationToken);

    private sealed record TeamRow(Guid Id, Guid SiteId, string? Name, Guid ManagerUserId, string ManagerName)
    {
        public ResolvedTeam ToResolved(IReadOnlySet<Guid> members, IReadOnlyList<string> unresolved) =>
            new(Id, SiteId, Name, ManagerUserId, ManagerName, members, unresolved);
    }
}
