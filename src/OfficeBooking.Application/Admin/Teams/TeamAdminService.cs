using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Admin.Bookings;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Admin.Teams;

/// <summary>A site on the teams page; <c>CanManage</c> = the user may create and change teams there.</summary>
public sealed record TeamSiteOption(Guid Id, string Name, bool IsActive, bool CanManage);

/// <summary>A team in the site's list.</summary>
public sealed record TeamListItem(
    Guid Id,
    string DisplayName,
    Guid ManagerUserId,
    string ManagerName,
    bool ManagerIsActive,
    int UserCount,
    int GroupCount,
    int PeopleCount);

/// <summary>The teams page: the sites the user sees teams on and the teams of the selected site.</summary>
/// <param name="Sites">Sites with team management, plus sites where the user owns a team (read-only).</param>
/// <param name="SiteId">Selected site (<c>null</c> when there is none).</param>
/// <param name="SiteName">Its name.</param>
/// <param name="CanManage">The user may create and change teams on the selected site.</param>
/// <param name="Teams">All teams of the site for team managers; only the user's own teams for a Group Manager.</param>
public sealed record TeamsOverview(
    IReadOnlyList<TeamSiteOption> Sites,
    Guid? SiteId,
    string? SiteName,
    bool CanManage,
    IReadOnlyList<TeamListItem> Teams);

/// <summary>A direct member of a team (a user or an AD group) as a row that can be removed.</summary>
public sealed record TeamMemberItem(
    Guid Id,
    bool IsGroup,
    string Name,
    string? DomainUsername,
    Guid? UserId,
    bool IsActive,
    int? GroupPeopleCount,
    DateTimeOffset CreatedAt,
    string? CreatedBy);

/// <summary>
/// A person in the team (directly or through groups) with the markers the team page shows: <c>Via</c> how they are in the
/// team, <c>OtherTeams</c> the other teams of the site they are in, <c>HasSiteAccess</c> whether they can book on the
/// site themselves (<c>null</c> = unknown, the directory could not answer).
/// </summary>
public sealed record TeamPerson(
    Guid UserId,
    string DisplayName,
    string DomainUsername,
    IReadOnlyList<string> Via,
    IReadOnlyList<string> OtherTeams,
    bool? HasSiteAccess);

/// <summary>One team with its members and the people they resolve to.</summary>
public sealed record TeamDetails(
    Guid Id,
    Guid SiteId,
    string SiteName,
    string? Name,
    string DisplayName,
    Guid ManagerUserId,
    string ManagerName,
    string ManagerUsername,
    bool ManagerIsActive,
    bool CanManage,
    IReadOnlyList<TeamMemberItem> Members,
    IReadOnlyList<TeamPerson> People,
    IReadOnlyList<string> UnresolvedGroups);

/// <summary>A team on a user's detail page.</summary>
public sealed record UserTeamItem(Guid TeamId, string DisplayName, Guid SiteId, string SiteName);

/// <summary>
/// The teams of one user on the sites the viewer manages teams on: <c>MemberOf</c> (directly or through an AD group) and
/// <c>Manages</c> (as Group Manager).
/// </summary>
public sealed record UserTeams(IReadOnlyList<UserTeamItem> MemberOf, IReadOnlyList<UserTeamItem> Manages);

/// <summary>A user offered by the person pickers of the team pages.</summary>
public sealed record TeamUserOption(Guid Id, string DisplayName, string DomainUsername)
{
    public string Text => $"{DisplayName} ({DomainUsername})";
}

/// <summary>
/// Teams and their Group Managers (T27, ADR-053). Teams are managed by the site's Site Admins and Site Managers and by
/// Global Admins (<see cref="AccessScopeExtensions.CanManageTeams"/>, site read from the database); a Group Manager sees
/// their own teams read-only. Every change is audited (tracked EF changes) and refreshes the Group Manager's cached
/// access, so new rights apply on their next request (other servers within the cache period).
/// </summary>
public interface ITeamAdminService
{
    Task<TeamsOverview> GetOverviewAsync(Guid? siteId, CancellationToken cancellationToken = default);

    Task<AdminResult<TeamDetails>> GetAsync(Guid teamId, CancellationToken cancellationToken = default);

    /// <summary>Creates a team; <paramref name="manager"/> is "Display Name (DOMAIN\name)", a sign-in name or a unique display name.</summary>
    Task<AdminResult<Guid>> CreateAsync(Guid siteId, string? manager, string? name, CancellationToken cancellationToken = default);

    Task<AdminResult> RenameAsync(Guid teamId, string? name, CancellationToken cancellationToken = default);

    Task<AdminResult> ChangeManagerAsync(Guid teamId, string? manager, CancellationToken cancellationToken = default);

    /// <summary>Deletes a team and its members (bookings are not touched).</summary>
    Task<AdminResult> DeleteAsync(Guid teamId, CancellationToken cancellationToken = default);

    Task<AdminResult> AddUserAsync(Guid teamId, string? user, CancellationToken cancellationToken = default);

    /// <returns><c>false</c> when the directory could not be reached to confirm that the group exists.</returns>
    Task<AdminResult<bool>> AddGroupAsync(Guid teamId, string? groupName, CancellationToken cancellationToken = default);

    Task<AdminResult> RemoveMemberAsync(Guid memberId, CancellationToken cancellationToken = default);

    /// <summary>A user's teams for their detail page (only teams on sites where the viewer manages teams).</summary>
    Task<UserTeams> GetUserTeamsAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Active users matching <paramref name="term"/> (≥ 2 characters, at most 10) for team managers of the site.</summary>
    Task<IReadOnlyList<TeamUserOption>> SearchUsersAsync(Guid siteId, string? term, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ITeamAdminService"/>
public sealed partial class TeamAdminService(
    IAppDbContext db,
    IAccessScope scope,
    ICurrentActor actor,
    IDirectoryService directory,
    ITeamMembership membership,
    ISiteUsersQueries siteUsers,
    IUserAccessCache accessCache,
    ILogger<TeamAdminService> logger) : ITeamAdminService
{
    private const string Module = "Admin";
    private const int MaxSearchResults = 10;
    private const int MinSearchLength = 2;

    public async Task<TeamsOverview> GetOverviewAsync(Guid? siteId, CancellationToken cancellationToken = default)
    {
        var me = actor.UserId ?? Guid.Empty;
        List<Guid> managed = [.. scope.AdministeredSiteIds.Union(scope.ManagedSiteIds)];
        List<Guid> owned = [.. scope.TeamMemberIds.Keys];
        var all = scope.IsGlobalAdmin;
        var sites = (await db.Sites.AsNoTracking()
                .Where(s => all || managed.Contains(s.Id) || owned.Contains(s.Id))
                .OrderBy(s => s.Name)
                .Select(s => new { s.Id, s.Name, s.IsActive })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .Select(s => new TeamSiteOption(s.Id, s.Name, s.IsActive, scope.CanManageTeams(s.Id)))
            .ToList();

        var site = sites.FirstOrDefault(s => s.Id == siteId) ?? sites.FirstOrDefault(s => s.IsActive) ?? sites.FirstOrDefault();
        if (site is null)
        {
            return new TeamsOverview(sites, null, null, false, []);
        }

        var teams = await membership.GetSiteTeamsAsync(site.Id, cancellationToken).ConfigureAwait(false);
        if (!site.CanManage)
        {
            teams = [.. teams.Where(t => t.ManagerUserId == me)];
        }

        var teamIds = teams.Select(t => t.Id).ToList();
        var counts = await db.TeamMembers.AsNoTracking()
            .Where(m => teamIds.Contains(m.TeamId))
            .GroupBy(m => m.TeamId)
            .Select(g => new { TeamId = g.Key, Users = g.Count(m => m.UserId != null), Groups = g.Count(m => m.UserId == null) })
            .ToDictionaryAsync(g => g.TeamId, cancellationToken)
            .ConfigureAwait(false);
        var managerIds = teams.Select(t => t.ManagerUserId).Distinct().ToList();
        var activeManagers = await db.Users.AsNoTracking()
            .Where(u => managerIds.Contains(u.Id) && u.IsActive)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var items = teams
            .OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(t => new TeamListItem(
                t.Id,
                t.DisplayName,
                t.ManagerUserId,
                t.ManagerName,
                activeManagers.Contains(t.ManagerUserId),
                counts.TryGetValue(t.Id, out var c) ? c.Users : 0,
                counts.TryGetValue(t.Id, out var g) ? g.Groups : 0,
                t.MemberUserIds.Count))
            .ToList();
        return new TeamsOverview(sites, site.Id, site.Name, site.CanManage, items);
    }

    public async Task<AdminResult<TeamDetails>> GetAsync(Guid teamId, CancellationToken cancellationToken = default)
    {
        var team = await (
                from t in db.Teams.AsNoTracking()
                join s in db.Sites on t.SiteId equals s.Id
                join u in db.Users on t.ManagerUserId equals u.Id
                where t.Id == teamId
                select new { t.Id, t.SiteId, SiteName = s.Name, t.Name, t.ManagerUserId, u.DisplayName, u.DomainUsername, u.IsActive })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (team is null)
        {
            return AdminResult<TeamDetails>.From(AdminResult.NotFound());
        }

        var canManage = scope.CanManageTeams(team.SiteId);
        if (!canManage && team.ManagerUserId != actor.UserId)
        {
            using var _ = logger.BeginOperation(Module, "ViewTeam", team.SiteId);
            LogForbidden("ViewTeam", team.SiteId);
            return AdminResult<TeamDetails>.From(AdminResult.Forbidden());
        }

        var rows = await (
                from m in db.TeamMembers.AsNoTracking()
                where m.TeamId == teamId
                join u in db.Users on m.UserId equals u.Id into users
                from u in users.DefaultIfEmpty()
                select new
                {
                    m.Id, m.UserId, m.GroupName, m.CreatedAt, m.CreatedBy,
                    DisplayName = u == null ? null : u.DisplayName,
                    DomainUsername = u == null ? null : u.DomainUsername,
                    IsActive = u != null && u.IsActive,
                })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // People: direct members plus each group's members (resolved one group at a time to tell where people come from).
        var siteTeams = await membership.GetSiteTeamsAsync(team.SiteId, cancellationToken).ConfigureAwait(false);
        var via = new Dictionary<Guid, List<string>>();
        void AddVia(Guid userId, string how)
        {
            if (!via.TryGetValue(userId, out var list))
            {
                via[userId] = list = [];
            }

            list.Add(how);
        }

        foreach (var row in rows.Where(r => r.UserId is not null && r.IsActive))
        {
            AddVia(row.UserId!.Value, "Added directly");
        }

        var groupCounts = new Dictionary<Guid, int?>();
        var unresolved = new List<string>();
        foreach (var row in rows.Where(r => r.GroupName is not null))
        {
            var sids = await directory.GetGroupMemberSidsAsync(row.GroupName!, cancellationToken).ConfigureAwait(false);
            if (sids is null)
            {
                unresolved.Add(row.GroupName!);
                groupCounts[row.Id] = null;
                continue;
            }

            List<string> upper = [.. sids.Select(s => s.ToUpperInvariant()).Distinct()];
            var ids = upper.Count == 0
                ? []
                : await db.Users.AsNoTracking()
                    .Where(u => upper.Contains(u.ObjectSid) && u.IsActive)
                    .Select(u => u.Id)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
            groupCounts[row.Id] = ids.Count;
            foreach (var id in ids)
            {
                AddVia(id, "Group " + row.GroupName);
            }
        }

        var personIds = via.Keys.ToList();
        var people = await db.Users.AsNoTracking()
            .Where(u => personIds.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.DomainUsername })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var reaching = await siteUsers.GetReachingUsersAsync(team.SiteId, cancellationToken).ConfigureAwait(false);
        var accessKnown = reaching.UnresolvedGroups.Count == 0;
        var otherTeams = siteTeams.Where(t => t.Id != teamId).OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

        var persons = people
            .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(p => new TeamPerson(
                p.Id,
                p.DisplayName,
                p.DomainUsername,
                via[p.Id],
                [.. otherTeams.Where(t => t.MemberUserIds.Contains(p.Id)).Select(t => t.DisplayName)],
                reaching.UserIds.Contains(p.Id) ? true : accessKnown ? false : null))
            .ToList();

        var members = rows
            .Select(r => new TeamMemberItem(
                r.Id,
                r.GroupName is not null,
                r.GroupName ?? r.DisplayName ?? "(unknown user)",
                r.DomainUsername,
                r.UserId,
                r.GroupName is not null || r.IsActive,
                r.GroupName is null ? null : groupCounts.GetValueOrDefault(r.Id),
                r.CreatedAt,
                r.CreatedBy))
            .OrderBy(m => m.IsGroup ? 0 : 1)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return AdminResult<TeamDetails>.Ok(new TeamDetails(
            team.Id, team.SiteId, team.SiteName, team.Name, Team.DisplayName(team.Name, team.DisplayName), team.ManagerUserId,
            team.DisplayName, team.DomainUsername, team.IsActive, canManage, members, persons, unresolved));
    }

    public async Task<AdminResult<Guid>> CreateAsync(Guid siteId, string? manager, string? name, CancellationToken cancellationToken = default)
    {
        const string action = "CreateTeam";
        using var _ = logger.BeginOperation(Module, action, siteId);
        if (!await db.Sites.AsNoTracking().AnyAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false))
        {
            return AdminResult<Guid>.From(AdminResult.NotFound());
        }

        if (!scope.CanManageTeams(siteId))
        {
            LogForbidden(action, siteId);
            return AdminResult<Guid>.From(AdminResult.Forbidden());
        }

        var user = await ResolveUserAsync(manager, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminResult<Guid>.From(Invalid("Manager", "Pick the group manager from the list, or enter their sign-in name (DOMAIN\\name). They must have opened the app once."));
        }

        Team team;
        try
        {
            team = Team.Create(siteId, user.Id, name);
        }
        catch (DomainValidationException ex)
        {
            return AdminResult<Guid>.From(Invalid("Name", ex.Message, ex.Code));
        }

        db.Teams.Add(team);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<Guid>.From(saved);
        }

        accessCache.InvalidateUser(user.ObjectSid);
        LogTeamChanged(action, team.Id, siteId);
        return AdminResult<Guid>.Ok(team.Id);
    }

    public async Task<AdminResult> RenameAsync(Guid teamId, string? name, CancellationToken cancellationToken = default)
    {
        const string action = "RenameTeam";
        using var _ = logger.BeginOperation(Module, action);
        var (team, failure) = await LoadTeamAsync(teamId, action, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        try
        {
            team!.Rename(name);
        }
        catch (DomainValidationException ex)
        {
            return Invalid("Name", ex.Message, ex.Code);
        }

        return await SaveAndRefreshAsync(team, action, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> ChangeManagerAsync(Guid teamId, string? manager, CancellationToken cancellationToken = default)
    {
        const string action = "ChangeTeamManager";
        using var _ = logger.BeginOperation(Module, action);
        var (team, failure) = await LoadTeamAsync(teamId, action, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var user = await ResolveUserAsync(manager, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return Invalid("Manager", "Pick the new group manager from the list, or enter their sign-in name (DOMAIN\\name).");
        }

        var previous = team!.ManagerUserId;
        team.ChangeManager(user.Id);
        var result = await SaveAndRefreshAsync(team, action, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            await InvalidateAsync(previous, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public async Task<AdminResult> DeleteAsync(Guid teamId, CancellationToken cancellationToken = default)
    {
        const string action = "DeleteTeam";
        using var _ = logger.BeginOperation(Module, action);
        var (team, failure) = await LoadTeamAsync(teamId, action, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        // Tracked removals: every member row and the team get their own audit entry.
        var members = await db.TeamMembers.Where(m => m.TeamId == teamId).ToListAsync(cancellationToken).ConfigureAwait(false);
        db.TeamMembers.RemoveRange(members);
        db.Teams.Remove(team!);
        return await SaveAndRefreshAsync(team!, action, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> AddUserAsync(Guid teamId, string? user, CancellationToken cancellationToken = default)
    {
        const string action = "AddTeamUser";
        using var _ = logger.BeginOperation(Module, action);
        var (team, failure) = await LoadTeamAsync(teamId, action, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var found = await ResolveUserAsync(user, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return Invalid("User", "Pick the person from the list, or enter their sign-in name (DOMAIN\\name). They must have opened the app once, or add their AD group instead.");
        }

        if (await db.TeamMembers.AnyAsync(m => m.TeamId == teamId && m.UserId == found.Id, cancellationToken).ConfigureAwait(false))
        {
            return Invalid("User", "This person is already a member of the team.");
        }

        db.TeamMembers.Add(TeamMember.ForUser(team!, found.Id));
        return await SaveAndRefreshAsync(team!, action, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult<bool>> AddGroupAsync(Guid teamId, string? groupName, CancellationToken cancellationToken = default)
    {
        const string action = "AddTeamGroup";
        using var _ = logger.BeginOperation(Module, action);
        var (team, failure) = await LoadTeamAsync(teamId, action, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return AdminResult<bool>.From(failure);
        }

        TeamMember member;
        try
        {
            member = TeamMember.ForGroup(team!, groupName!);
        }
        catch (DomainValidationException ex)
        {
            return AdminResult<bool>.From(Invalid("GroupName", ex.Message, ex.Code));
        }

        if (await db.TeamMembers.AnyAsync(m => m.TeamId == teamId && m.NormalizedGroupName == member.NormalizedGroupName, cancellationToken).ConfigureAwait(false))
        {
            return AdminResult<bool>.From(Invalid("GroupName", "This group is already a member of the team."));
        }

        var exists = await directory.GroupExistsAsync(member.GroupName!, cancellationToken).ConfigureAwait(false);
        if (exists == false)
        {
            return AdminResult<bool>.From(Invalid("GroupName", "No security group with this name was found in Active Directory.", "GroupName.NotInDirectory"));
        }

        db.TeamMembers.Add(member);
        var saved = await SaveAndRefreshAsync(team!, action, cancellationToken).ConfigureAwait(false);
        return saved.Succeeded ? AdminResult<bool>.Ok(exists == true) : AdminResult<bool>.From(saved);
    }

    public async Task<AdminResult> RemoveMemberAsync(Guid memberId, CancellationToken cancellationToken = default)
    {
        const string action = "RemoveTeamMember";
        using var _ = logger.BeginOperation(Module, action);
        var member = await db.TeamMembers.FirstOrDefaultAsync(m => m.Id == memberId, cancellationToken).ConfigureAwait(false);
        if (member is null)
        {
            return AdminResult.NotFound();
        }

        var (team, failure) = await LoadTeamAsync(member.TeamId, action, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        db.TeamMembers.Remove(member);
        return await SaveAndRefreshAsync(team!, action, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TeamUserOption>> SearchUsersAsync(Guid siteId, string? term, CancellationToken cancellationToken = default)
    {
        var trimmed = term?.Trim();
        if (!scope.CanManageTeams(siteId) || trimmed is null || trimmed.Length < MinSearchLength)
        {
            return [];
        }

        var upper = trimmed.ToUpperInvariant();
        return await db.Users.AsNoTracking()
            .Where(u => u.IsActive && (u.DisplayName.ToUpper().Contains(upper) || u.NormalizedDomainUsername.Contains(upper)))
            .OrderBy(u => u.DisplayName).ThenBy(u => u.DomainUsername)
            .Take(MaxSearchResults)
            .Select(u => new TeamUserOption(u.Id, u.DisplayName, u.DomainUsername))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<UserTeams> GetUserTeamsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var sid = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.ObjectSid)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (sid is null)
        {
            return new UserTeams([], []);
        }

        var groups = await db.TeamMembers.AsNoTracking().AnyAsync(m => m.NormalizedGroupName != null, cancellationToken).ConfigureAwait(false)
            ? await directory.GetGroupNamesAsync(sid, cancellationToken).ConfigureAwait(false)
            : [];
        var memberOf = await membership.GetTeamsOfUserAsync(userId, groups, cancellationToken).ConfigureAwait(false);
        var manages = await db.Teams.AsNoTracking()
            .Where(t => t.ManagerUserId == userId)
            .Select(t => t.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        List<Guid> teamIds = [.. memberOf.Select(t => t.Id).Union(manages)];
        var rows = await (
                from t in db.Teams.AsNoTracking()
                join s in db.Sites on t.SiteId equals s.Id
                join u in db.Users on t.ManagerUserId equals u.Id
                where teamIds.Contains(t.Id)
                select new { t.Id, t.Name, ManagerName = u.DisplayName, t.SiteId, SiteName = s.Name, t.ManagerUserId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var visible = rows
            .Where(r => scope.CanManageTeams(r.SiteId))
            .OrderBy(r => r.SiteName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => Team.DisplayName(r.Name, r.ManagerName), StringComparer.OrdinalIgnoreCase)
            .ToList();
        var memberIds = memberOf.Select(t => t.Id).ToHashSet();
        return new UserTeams(
            [.. visible.Where(r => memberIds.Contains(r.Id)).Select(r => new UserTeamItem(r.Id, Team.DisplayName(r.Name, r.ManagerName), r.SiteId, r.SiteName))],
            [.. visible.Where(r => r.ManagerUserId == userId).Select(r => new UserTeamItem(r.Id, Team.DisplayName(r.Name, r.ManagerName), r.SiteId, r.SiteName))]);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    /// <summary>The team (tracked) when it exists and the user may manage teams on its site (read from the database).</summary>
    private async Task<(Team? Team, AdminResult? Failure)> LoadTeamAsync(Guid teamId, string action, CancellationToken cancellationToken)
    {
        var team = await db.Teams.FirstOrDefaultAsync(t => t.Id == teamId, cancellationToken).ConfigureAwait(false);
        if (team is null)
        {
            return (null, AdminResult.NotFound());
        }

        if (!scope.CanManageTeams(team.SiteId))
        {
            LogForbidden(action, team.SiteId);
            return (null, AdminResult.Forbidden());
        }

        return (team, null);
    }

    private async Task<AdminResult> SaveAndRefreshAsync(Team team, string action, CancellationToken cancellationToken)
    {
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return saved;
        }

        await InvalidateAsync(team.ManagerUserId, cancellationToken).ConfigureAwait(false);
        LogTeamChanged(action, team.Id, team.SiteId);
        return AdminResult.Ok();
    }

    /// <summary>The Group Manager's team members are cached with their roles – reload them on the next request.</summary>
    private async Task InvalidateAsync(Guid managerUserId, CancellationToken cancellationToken)
    {
        var sid = await db.Users.AsNoTracking()
            .Where(u => u.Id == managerUserId)
            .Select(u => u.ObjectSid)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (sid is not null)
        {
            accessCache.InvalidateUser(sid);
        }
    }

    /// <summary>
    /// "Display Name (DOMAIN\name)" as offered by the picker, a sign-in name, or a display name that matches exactly one
    /// active user.
    /// </summary>
    private async Task<UserRow?> ResolveUserAsync(string? text, CancellationToken cancellationToken)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        var username = trimmed;
        var open = trimmed.LastIndexOf('(');
        if (open >= 0 && trimmed.EndsWith(')'))
        {
            username = trimmed[(open + 1)..^1].Trim();
        }

        var normalized = User.NormalizeUsername(username);
        var byUsername = await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.NormalizedDomainUsername == normalized)
            .Select(u => new UserRow(u.Id, u.ObjectSid))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (byUsername is not null)
        {
            return byUsername;
        }

        var upper = trimmed.ToUpperInvariant();
        var byName = await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.DisplayName.ToUpper() == upper)
            .Select(u => new UserRow(u.Id, u.ObjectSid))
            .Take(2)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return byName.Count == 1 ? byName[0] : null;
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
            LogInvalid("Team.Duplicate");
            return AdminResult.Invalid(string.Empty, "This member was just added by someone else. Reload the page.");
        }
    }

    private AdminResult Invalid(string field, string message, string? code = null)
    {
        LogInvalid(code ?? field);
        return AdminResult.Invalid(field, message);
    }

    private sealed record UserRow(Guid Id, string ObjectSid);

    [LoggerMessage(Level = LogLevel.Information, Message = "{AdminAction}: team {TeamId} on site {TargetSiteId}")]
    private partial void LogTeamChanged(string adminAction, Guid teamId, Guid targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin input rejected: {ValidationCode}")]
    private partial void LogInvalid(string validationCode);
}
