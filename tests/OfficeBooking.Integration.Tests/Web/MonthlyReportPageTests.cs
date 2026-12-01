using System.Net;
using System.Text;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Monthly report page (T29, ADR-055): who may open it and download what (allowed + forbidden, tampered site ids and
/// formats), the downloaded files, and the menu entry / links from the dashboard and attendance pages.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class MonthlyReportPageTests(PostgresWebApplicationFactory factory)
{
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    [Fact]
    public async Task Page_IsOpenToPowerUsersAndUp_AndGroupManagers_ForbiddenForOthers()
    {
        var world = await ArrangeAsync();
        var path = $"/Admin/Reports?site={world.Site.Id}&month=2026-11";

        foreach (var user in new[] { world.Manager.DomainUsername, world.Admin.DomainUsername, GlobalAdmin, world.GroupManager.DomainUsername, world.PowerUser.DomainUsername })
        {
            using var client = new PageClient(factory, user);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).Status);
        }

        using var member = new PageClient(factory, world.Member.DomainUsername);
        using var otherManager = new PageClient(factory, world.OtherManager.DomainUsername);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherManager.GetAsync(path)).Status); // tampered site id
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/Admin/Reports?site={Guid.CreateVersion7()}")).Status);
    }

    [Fact]
    public async Task Page_OffersTheFormatsOfTheRole()
    {
        var world = await ArrangeAsync();
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var power = new PageClient(factory, world.PowerUser.DomainUsername);
        using var gm = new PageClient(factory, world.GroupManager.DomainUsername);

        var managerPage = await manager.GetPageAsync($"/Admin/Reports?site={world.Site.Id}&month=2026-11");
        var powerPage = await power.GetPageAsync($"/Admin/Reports?site={world.Site.Id}&month=2026-11");
        var gmPage = await gm.GetPageAsync("/Admin/Reports?month=2026-11"); // the only site is preselected

        Assert.Contains("November 2026", managerPage, StringComparison.Ordinal);
        foreach (var id in new[] { "download-pdf", "download-attendance-csv", "download-overview-csv", "contents-overview", "contents-attendance" })
        {
            Assert.Contains($"data-testid=\"{id}\"", managerPage, StringComparison.Ordinal);
        }

        Assert.Contains("data-testid=\"download-overview-csv\"", powerPage, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"download-attendance-csv\"", powerPage, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"download-attendance-csv\"", gmPage, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"download-overview-csv\"", gmPage, StringComparison.Ordinal);
        Assert.Contains("for the members of your teams", gmPage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Download_ReturnsTheFile_AndRefusesFormatsAndSitesOutsideTheRole()
    {
        var world = await ArrangeAsync();
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var power = new PageClient(factory, world.PowerUser.DomainUsername);
        using var otherManager = new PageClient(factory, world.OtherManager.DomainUsername);
        var page = await manager.GetPageAsync($"/Admin/Reports?site={world.Site.Id}&month=2026-11");
        var powerPage = await power.GetPageAsync($"/Admin/Reports?site={world.Site.Id}&month=2026-11");
        var otherPage = await otherManager.GetPageAsync("/Admin/Reports");
        (string, string)[] Fields(string format) => [("site", world.Site.Id.ToString()), ("month", "2026-11"), ("format", format)];

        var (status, body, response) = await manager.PostRawAsync("/Admin/Reports", page, Fields("Pdf"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Matches("^monthly-report-[a-z0-9-]+-2026-11\\.pdf$", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(body, 0, 5));
        response.Dispose();

        (status, body, response) = await manager.PostRawAsync("/Admin/Reports", page, Fields("AttendanceCsv"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(world.Member.DomainUsername, Encoding.UTF8.GetString(body), StringComparison.Ordinal);
        response.Dispose();

        (status, _, response) = await power.PostRawAsync("/Admin/Reports", powerPage, Fields("AttendanceCsv"));
        Assert.Equal(HttpStatusCode.Forbidden, status);
        response.Dispose();

        (status, _, response) = await otherManager.PostRawAsync("/Admin/Reports", otherPage, Fields("Pdf"));
        Assert.Equal(HttpStatusCode.Forbidden, status); // tampered site id in the form
        response.Dispose();

        var invalid = await manager.PostAsync("/Admin/Reports", page, Fields("Excel"));
        Assert.Equal(HttpStatusCode.OK, invalid.Status);
        Assert.Contains("data-testid=\"report-errors\"", invalid.Html, StringComparison.Ordinal);

        var tooFar = await manager.PostAsync("/Admin/Reports", page, ("site", world.Site.Id.ToString()), ("month", "2099-01"), ("format", "Pdf"));
        Assert.Contains("within five years", tooFar.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Menu_ShowsMonthlyReport_ToPowerUsersAndGroupManagers_AndTheStatisticsPagesLinkToIt()
    {
        var world = await ArrangeAsync();
        using var power = new PageClient(factory, world.PowerUser.DomainUsername);
        using var gm = new PageClient(factory, world.GroupManager.DomainUsername);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);

        Assert.Contains("/Admin/Reports", await power.GetPageAsync("/Admin"), StringComparison.Ordinal);
        Assert.Contains("/Admin/Reports", await gm.GetPageAsync("/Admin"), StringComparison.Ordinal);

        var dashboard = await manager.GetPageAsync($"/Admin/Dashboard?site={world.Site.Id}&from=2026-11-01&to=2026-11-30");
        var attendance = await manager.GetPageAsync($"/Admin/Attendance?site={world.Site.Id}&from=2026-11-01&to=2026-11-30");
        Assert.Contains($"/Admin/Reports?site={world.Site.Id}&amp;month=2026-11", dashboard, StringComparison.Ordinal);
        Assert.Contains($"/Admin/Reports?site={world.Site.Id}&amp;month=2026-11", attendance, StringComparison.Ordinal);
    }

    private sealed record World(Site Site, User Manager, User Admin, User GroupManager, User PowerUser, User OtherManager, User Member);

    /// <summary>A site with team "Sales" (GroupManager: Member), a Site Manager, a Site Admin, a Power User and a manager of another site.</summary>
    private async Task<World> ArrangeAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, _) = TestData.AddSiteWithDesks(db, 2);
        var (otherSite, _, _) = TestData.AddSiteWithDesks(db, 1);
        var (manager, admin, gm, power, otherManager, member) =
            (TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db));
        db.UserRoleAssignments.AddRange(
            UserRoleAssignment.GrantSiteRole(manager.Id, AppRole.SiteManager, site.Id),
            UserRoleAssignment.GrantSiteAdmin(admin.Id, site.Id),
            UserRoleAssignment.GrantSiteRole(power.Id, AppRole.PowerUser, site.Id),
            UserRoleAssignment.GrantSiteRole(otherManager.Id, AppRole.SiteManager, otherSite.Id));
        var sales = Team.Create(site.Id, gm.Id, "Sales");
        db.Teams.Add(sales);
        db.TeamMembers.Add(TeamMember.ForUser(sales, member.Id));
        await db.SaveChangesAsync();
        return new World(site, manager, admin, gm, power, otherManager, member);
    }
}
