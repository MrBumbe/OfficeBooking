using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Team pages (T27, ADR-053): who may open and change teams (allowed + forbidden, also tampered posts), the full team
/// life cycle through the GUI with audit entries, the "member of n teams" and "no booking access" markers, the user's
/// detail page, and the Group Manager's admin area (lists, no dashboard) – with immediate effect of team changes.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class TeamPagesTests(PostgresWebApplicationFactory factory)
{
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    [Fact]
    public async Task TeamsPages_AreForTeamManagersOfTheSite_GroupManagersReadOnly_OthersForbidden()
    {
        var world = await ArrangeAsync();
        var index = $"/Admin/Teams?site={world.Site.Id}";
        var details = $"/Admin/Teams/{world.TeamId}";

        using var siteManager = new PageClient(factory, world.SiteManager.DomainUsername);
        using var siteAdmin = new PageClient(factory, world.SiteAdmin.DomainUsername);
        using var global = new PageClient(factory, GlobalAdmin);
        using var powerUser = new PageClient(factory, world.PowerUser.DomainUsername);
        using var otherManager = new PageClient(factory, world.OtherSiteManager.DomainUsername);
        using var groupManager = new PageClient(factory, world.GroupManager.DomainUsername);
        using var member = new PageClient(factory, world.Member.DomainUsername);

        foreach (var client in new[] { siteManager, siteAdmin, global })
        {
            var list = await client.GetPageAsync(index);
            Assert.Contains("data-testid=\"team-create-form\"", list, StringComparison.Ordinal);
            Assert.Contains("Sales", list, StringComparison.Ordinal);
            Assert.Contains("data-testid=\"team-add-user-form\"", await client.GetPageAsync(details), StringComparison.Ordinal);
        }

        // Group Manager: own team read-only.
        var own = await groupManager.GetPageAsync(index);
        Assert.DoesNotContain("data-testid=\"team-create-form\"", own, StringComparison.Ordinal);
        Assert.Contains("Sales", own, StringComparison.Ordinal);
        var ownDetails = await groupManager.GetPageAsync(details);
        Assert.Contains(world.Member.DisplayName, ownDetails, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"team-add-user-form\"", ownDetails, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"team-delete-form\"", ownDetails, StringComparison.Ordinal);

        // Power User (no team management), another site's manager, another team's Group Manager, a regular user.
        Assert.DoesNotContain("data-testid=\"team-row\"", await powerUser.GetPageAsync(index), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await powerUser.GetAsync(details)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherManager.GetAsync(details)).Status);
        Assert.DoesNotContain("data-testid=\"team-row\"", (await otherManager.GetAsync(index)).Html, StringComparison.Ordinal); // their own site
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(index)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(details)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await siteManager.GetAsync($"/Admin/Teams/{Guid.CreateVersion7()}")).Status);
    }

    [Fact]
    public async Task ChangesByUnauthorizedUsers_AreForbidden_AndChangeNothing()
    {
        var world = await ArrangeAsync();
        using var otherManager = new PageClient(factory, world.OtherSiteManager.DomainUsername);
        using var groupManager = new PageClient(factory, world.GroupManager.DomainUsername);
        using var powerUser = new PageClient(factory, world.PowerUser.DomainUsername);

        // Token sources: pages with a form for each user.
        var otherPage = await otherManager.GetPageAsync($"/Admin/Teams?site={world.OtherSiteId}");
        var gmPage = await groupManager.GetPageAsync("/");
        var puPage = await powerUser.GetPageAsync("/");

        Assert.Equal(HttpStatusCode.Forbidden, (await otherManager.PostAsync($"/Admin/Teams?handler=Create&site={world.Site.Id}", otherPage,
            ("Create.Manager", world.Member.DomainUsername))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherManager.PostAsync($"/Admin/Teams/{world.TeamId}?handler=AddUser", otherPage,
            ("AddUser.User", world.Outsider.DomainUsername))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await groupManager.PostAsync($"/Admin/Teams/{world.TeamId}?handler=AddUser", gmPage,
            ("AddUser.User", world.Outsider.DomainUsername))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await groupManager.PostAsync($"/Admin/Teams/{world.TeamId}?handler=Delete", gmPage)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await powerUser.PostAsync($"/Admin/Teams?handler=Create&site={world.Site.Id}", puPage,
            ("Create.Manager", world.PowerUser.DomainUsername))).Status);

        await using var arrange = Arrange(out var db);
        Assert.Equal(1, await db.Teams.CountAsync(t => t.SiteId == world.Site.Id));
        Assert.Equal(1, await db.TeamMembers.CountAsync(m => m.TeamId == world.TeamId));
    }

    [Fact]
    public async Task SiteManager_RunsTheTeamLifeCycle_AndEveryChangeIsAudited()
    {
        var world = await ArrangeAsync();
        using var manager = new PageClient(factory, world.SiteManager.DomainUsername);
        var index = await manager.GetPageAsync($"/Admin/Teams?site={world.Site.Id}");

        // Unknown manager → validation message, nothing created.
        var invalid = await manager.PostAsync($"/Admin/Teams?handler=Create&site={world.Site.Id}", index, ("Create.Manager", "DOMAIN\\nobody.here"));
        Assert.Equal(HttpStatusCode.OK, invalid.Status);
        Assert.Contains("Pick the group manager from the list", invalid.Html, StringComparison.Ordinal);

        var created = await manager.PostAsync($"/Admin/Teams?handler=Create&site={world.Site.Id}", index,
            ("Create.Manager", $"{world.Outsider.DisplayName} ({world.Outsider.DomainUsername})"), ("Create.Name", "Project Phoenix"));
        Assert.Equal(HttpStatusCode.Redirect, created.Status);
        var path = created.Location!;
        var page = await manager.GetPageAsync(path);
        Assert.Contains("Project Phoenix", page, StringComparison.Ordinal);
        var teamId = Guid.Parse(path[(path.LastIndexOf('/') + 1)..]);

        Assert.Equal(HttpStatusCode.Redirect, (await manager.PostAsync($"{path}?handler=AddUser", page, ("AddUser.User", world.Member.DomainUsername))).Status);
        var duplicate = await manager.PostAsync($"{path}?handler=AddUser", page, ("AddUser.User", world.Member.DomainUsername));
        Assert.Contains("already a member", duplicate.Html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await manager.PostAsync($"{path}?handler=AddGroup", page, ("AddGroup.GroupName", "OB-Alpha-Staff"))).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await manager.PostAsync($"{path}?handler=Rename", page, ("Rename.Name", "Phoenix"))).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await manager.PostAsync($"{path}?handler=Manager", page, ("Manager.Manager", world.GroupManager.DomainUsername))).Status);

        Guid groupMemberId;
        await using (var check = Arrange(out var db))
        {
            var team = await db.Teams.SingleAsync(t => t.Id == teamId);
            Assert.Equal(("Phoenix", world.GroupManager.Id), (team.Name, team.ManagerUserId));
            var members = await db.TeamMembers.Where(m => m.TeamId == teamId).ToListAsync();
            Assert.Equal(2, members.Count);
            groupMemberId = members.Single(m => m.IsGroup).Id;
        }

        page = await manager.GetPageAsync(path);
        Assert.Contains("OB-Alpha-Staff", page, StringComparison.Ordinal);
        var removed = await manager.PostAsync($"{path}?handler=RemoveMember&memberId={groupMemberId}", page);
        Assert.Equal(HttpStatusCode.Redirect, removed.Status);

        // A member id of another team cannot be removed through this team's page.
        Guid foreignMember;
        await using (var check = Arrange(out var db))
        {
            foreignMember = await db.TeamMembers.Where(m => m.TeamId == world.TeamId).Select(m => m.Id).SingleAsync();
        }

        Assert.Equal(HttpStatusCode.NotFound, (await manager.PostAsync($"{path}?handler=RemoveMember&memberId={foreignMember}", page)).Status);

        var deleted = await manager.PostAsync($"{path}?handler=Delete", page);
        Assert.Equal(HttpStatusCode.Redirect, deleted.Status);

        await using var verify = Arrange(out var verifyDb);
        Assert.False(await verifyDb.Teams.AnyAsync(t => t.Id == teamId));
        Assert.False(await verifyDb.TeamMembers.AnyAsync(m => m.TeamId == teamId));
        var audit = await verifyDb.AuditEntries
            .Where(a => a.SiteId == world.Site.Id && a.Username == world.SiteManager.DomainUsername
                        && (a.EntityType == nameof(Team) || a.EntityType == nameof(TeamMember)))
            .Select(a => new { a.EntityType, a.Action, a.Username })
            .ToListAsync();
        Assert.Contains(audit, a => a.EntityType == nameof(Team) && a.Action == AuditActions.Created && a.Username == world.SiteManager.DomainUsername);
        Assert.Contains(audit, a => a.EntityType == nameof(Team) && a.Action == AuditActions.Modified);
        Assert.Contains(audit, a => a.EntityType == nameof(Team) && a.Action == AuditActions.Deleted);
        Assert.Equal(2, audit.Count(a => a.EntityType == nameof(TeamMember) && a.Action == AuditActions.Created));
        Assert.Equal(2, audit.Count(a => a.EntityType == nameof(TeamMember) && a.Action == AuditActions.Deleted));
    }

    [Fact]
    public async Task TeamPage_MarksPeopleInSeveralTeams_AndWithoutBookingAccess_UserDetailsListsTheTeams()
    {
        var world = await ArrangeAsync(openToDomainUsers: false);
        await AddAsync(db =>
        {
            var project = Team.Create(world.Site.Id, world.SiteManager.Id, "Project X");
            db.Teams.Add(project);
            db.TeamMembers.Add(TeamMember.ForUser(project, world.Member.Id));
            db.TeamMembers.Add(TeamMember.ForUser(project, world.Outsider.Id));
            db.SiteAccessGrants.Add(SiteAccessGrant.ForUser(world.Site.Id, world.Outsider.Id));
        });

        using var admin = new PageClient(factory, world.SiteAdmin.DomainUsername);
        var page = await admin.GetPageAsync($"/Admin/Teams/{world.TeamId}");
        var member = PersonRow(page, world.Member.Id);
        Assert.Contains("data-testid=\"multi-team-marker\" data-team-count=\"2\"", member, StringComparison.Ordinal);
        Assert.Contains("Project X", member, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"team-person-no-access\"", member, StringComparison.Ordinal);

        var project = await admin.GetPageAsync($"/Admin/Teams?site={world.Site.Id}");
        var projectId = Regex.Match(project, "data-team-id=\"(?<id>[0-9a-f-]{36})\"[^>]*>\\s*<div class=\"flex-grow-1 min-w-0\">\\s*<a class=\"fw-medium\" href=\"[^\"]*\">Project X").Groups["id"].Value;
        var outsider = PersonRow(await admin.GetPageAsync($"/Admin/Teams/{projectId}"), world.Outsider.Id);
        Assert.DoesNotContain("data-testid=\"team-person-no-access\"", outsider, StringComparison.Ordinal); // has own access
        Assert.DoesNotContain("data-testid=\"multi-team-marker\"", outsider, StringComparison.Ordinal);

        var details = await admin.GetPageAsync($"/Admin/Users/Details/{world.Member.Id}");
        Assert.Contains("data-testid=\"user-teams\"", details, StringComparison.Ordinal);
        Assert.Contains("data-team-count=\"2\"", details, StringComparison.Ordinal);
        var managerDetails = await admin.GetPageAsync($"/Admin/Users/Details/{world.GroupManager.Id}");
        Assert.Contains("data-testid=\"user-teams-manages\"", managerDetails, StringComparison.Ordinal);

        // People list of the site: the member is marked too (once they can book there).
        await AddAsync(db => db.SiteAccessGrants.Add(SiteAccessGrant.ForUser(world.Site.Id, world.Member.Id)));
        using var siteManager = new PageClient(factory, world.SiteManager.DomainUsername);
        var people = await siteManager.GetPageAsync($"/Admin/Bookings/People?site={world.Site.Id}");
        Assert.Contains("data-testid=\"multi-team-marker\" data-team-count=\"2\"", people, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GroupManager_AdminArea_ShowsTeamLists_NotTheDashboard_AndTeamChangesApplyAtOnce()
    {
        var world = await ArrangeAsync();
        using var gm = new PageClient(factory, world.GroupManager.DomainUsername);

        var admin = await gm.GetPageAsync("/Admin");
        Assert.Contains("Site bookings", admin, StringComparison.Ordinal);
        Assert.Contains("/Admin/Teams", admin, StringComparison.Ordinal);
        Assert.DoesNotContain("/Admin/Dashboard", admin, StringComparison.Ordinal);
        Assert.Contains("group manager", admin, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await gm.GetAsync($"/Admin/Dashboard?site={world.Site.Id}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await gm.GetAsync("/Admin/Sites")).Status);

        var people = await gm.GetPageAsync($"/Admin/Bookings/People?site={world.Site.Id}");
        Assert.Contains("data-testid=\"site-people-team-only\"", people, StringComparison.Ordinal);
        Assert.Contains(world.Member.DisplayName, people, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Outsider.DisplayName, people, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"site-bookings-team-only\"", await gm.GetPageAsync($"/Admin/Bookings?site={world.Site.Id}"), StringComparison.Ordinal);
        Assert.Contains("data-testid=\"profile-group-manager\"", await gm.GetPageAsync("/Profile"), StringComparison.Ordinal);

        // The Site Manager adds the outsider to the team: the Group Manager's cached access is refreshed at once.
        using var manager = new PageClient(factory, world.SiteManager.DomainUsername);
        var page = await manager.GetPageAsync($"/Admin/Teams/{world.TeamId}");
        Assert.Equal(HttpStatusCode.Redirect, (await manager.PostAsync($"/Admin/Teams/{world.TeamId}?handler=AddUser", page,
            ("AddUser.User", world.Outsider.DomainUsername))).Status);
        Assert.Contains(world.Outsider.DisplayName, await gm.GetPageAsync($"/Admin/Bookings/People?site={world.Site.Id}"), StringComparison.Ordinal);

        // Deleting the team removes the Group Manager's admin area.
        page = await manager.GetPageAsync($"/Admin/Teams/{world.TeamId}");
        Assert.Equal(HttpStatusCode.Redirect, (await manager.PostAsync($"/Admin/Teams/{world.TeamId}?handler=Delete", page)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await gm.GetAsync("/Admin")).Status);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private sealed record World(
        Site Site, Guid OtherSiteId, Guid TeamId, User SiteManager, User SiteAdmin, User PowerUser, User OtherSiteManager,
        User GroupManager, User Member, User Outsider);

    /// <summary>Site with team "Sales" (Group Manager + Member) and the site roles; a second site with its own Site Manager.</summary>
    private async Task<World> ArrangeAsync(bool openToDomainUsers = true)
    {
        await using var arrange = Arrange(out var db);
        var (site, _, _) = TestData.AddSiteWithDesks(db, 1);
        var (otherSite, _, _) = TestData.AddSiteWithDesks(db, 1);
        if (!openToDomainUsers)
        {
            db.SiteAccessGrants.RemoveRange(db.SiteAccessGrants.Local.Where(g => g.SiteId == site.Id).ToList());
        }

        var users = Enumerable.Range(0, 7).Select(_ => TestData.AddUser(db)).ToList();
        var (siteManager, siteAdmin, powerUser, otherManager, groupManager, member, outsider) =
            (users[0], users[1], users[2], users[3], users[4], users[5], users[6]);
        db.UserRoleAssignments.AddRange(
            UserRoleAssignment.GrantSiteManager(siteManager.Id, site.Id),
            UserRoleAssignment.GrantSiteAdmin(siteAdmin.Id, site.Id),
            UserRoleAssignment.GrantPowerUser(powerUser.Id, site.Id),
            UserRoleAssignment.GrantSiteManager(otherManager.Id, otherSite.Id));
        var team = Team.Create(site.Id, groupManager.Id, "Sales");
        db.Teams.Add(team);
        db.TeamMembers.Add(TeamMember.ForUser(team, member.Id));
        await db.SaveChangesAsync();
        return new World(site, otherSite.Id, team.Id, siteManager, siteAdmin, powerUser, otherManager, groupManager, member, outsider);
    }

    /// <summary>The list item of one person on a team page.</summary>
    private static string PersonRow(string html, Guid userId)
    {
        var start = html.IndexOf($"data-testid=\"team-person\" data-user-id=\"{userId}\"", StringComparison.Ordinal);
        Assert.True(start >= 0, "person not listed");
        var end = html.IndexOf("</li>", start, StringComparison.Ordinal);
        return html[start..end];
    }

    private async Task AddAsync(Action<AppDbContext> change)
    {
        await using var arrange = Arrange(out var db);
        change(db);
        await db.SaveChangesAsync();
    }

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
