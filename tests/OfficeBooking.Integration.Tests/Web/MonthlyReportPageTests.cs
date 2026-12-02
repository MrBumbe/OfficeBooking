using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Monthly report pages (T29, ADR-055): who may open the picker and the printable report and download which CSV
/// (allowed + forbidden, tampered site ids and formats), no names for Power Users (report and dashboard), and the menu
/// entry / links from the dashboard and attendance pages.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class MonthlyReportPageTests(PostgresWebApplicationFactory factory)
{
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    /// <summary>A day in the previous month on the site (bookings in the past are arranged directly in the database).</summary>
    private static readonly DateOnly LastMonthDay = FirstOfMonth(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Stockholm).DateTime)).AddMonths(-1).AddDays(14);

    private static readonly string LastMonth = LastMonthDay.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Pages_AreOpenToPowerUsersAndUp_AndGroupManagers_ForbiddenForOthers()
    {
        var world = await ArrangeAsync();
        var picker = $"/Admin/Reports?site={world.Site.Id}&month={LastMonth}";
        var view = $"/Admin/Reports/View?site={world.Site.Id}&month={LastMonth}";

        foreach (var user in new[] { world.Manager.DomainUsername, world.Admin.DomainUsername, GlobalAdmin, world.GroupManager.DomainUsername, world.PowerUser.DomainUsername })
        {
            using var client = new PageClient(factory, user);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(picker)).Status);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(view)).Status);
        }

        using var member = new PageClient(factory, world.Member.DomainUsername);
        using var otherManager = new PageClient(factory, world.OtherManager.DomainUsername);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(picker)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(view)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherManager.GetAsync(picker)).Status); // tampered site id
        Assert.Equal(HttpStatusCode.Forbidden, (await otherManager.GetAsync(view)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/Admin/Reports?site={Guid.CreateVersion7()}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/Admin/Reports/View?site={Guid.CreateVersion7()}&month={LastMonth}")).Status);

        var invalid = await manager.GetPageAsync($"/Admin/Reports/View?site={world.Site.Id}&month=2099-01");
        Assert.Contains("data-testid=\"report-error\"", invalid, StringComparison.Ordinal);
        Assert.Contains("within five years", invalid, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Report_ShowsThePartsOfTheRole_PowerUsersSeeNoNames()
    {
        var world = await ArrangeAsync();
        await BookAsync(world.Desks[0].Id, world.Member.Id);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var power = new PageClient(factory, world.PowerUser.DomainUsername);
        using var gm = new PageClient(factory, world.GroupManager.DomainUsername);
        var view = $"/Admin/Reports/View?site={world.Site.Id}&month={LastMonth}";

        var managerReport = await manager.GetPageAsync(view);
        var powerReport = await power.GetPageAsync(view);
        var gmReport = await gm.GetPageAsync(view);

        Assert.Contains("data-testid=\"report-overview\"", managerReport, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"report-brand\"", managerReport, StringComparison.Ordinal); // brand on paper (T31)
        Assert.Contains("data-testid=\"report-attendance\"", managerReport, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"overview-top-users\"", managerReport, StringComparison.Ordinal);
        Assert.Contains(world.Member.DomainUsername, managerReport, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"report-personal-data\"", managerReport, StringComparison.Ordinal);
        Assert.Contains("data-ob-print", managerReport, StringComparison.Ordinal);

        Assert.Contains("data-testid=\"report-overview\"", powerReport, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"overview-bookings\">1<", powerReport, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"report-attendance\"", powerReport, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"overview-top-users\"", powerReport, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Member.DisplayName, powerReport, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Member.DomainUsername, powerReport, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"report-personal-data\"", powerReport, StringComparison.Ordinal);

        Assert.DoesNotContain("data-testid=\"report-overview\"", gmReport, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"report-attendance\"", gmReport, StringComparison.Ordinal);
        Assert.Contains(world.Member.DomainUsername, gmReport, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dashboard_ShowsMostActiveUsers_ToSiteManagers_NotToPowerUsers()
    {
        var world = await ArrangeAsync();
        await BookAsync(world.Desks[0].Id, world.Member.Id);
        var period = $"site={world.Site.Id}&from={LastMonth}-01&to={LastMonthDay.AddDays(1):yyyy-MM-dd}";
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var power = new PageClient(factory, world.PowerUser.DomainUsername);

        var managerPage = await manager.GetPageAsync($"/Admin/Dashboard?{period}");
        var powerPage = await power.GetPageAsync($"/Admin/Dashboard?{period}");

        Assert.Contains("data-testid=\"top-users\"", managerPage, StringComparison.Ordinal);
        Assert.Contains(world.Member.DisplayName, managerPage, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"top-users\"", powerPage, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Member.DisplayName, powerPage, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"kpi-bookings\">1<", powerPage, StringComparison.Ordinal); // figures stay
    }

    [Fact]
    public async Task Picker_OffersTheCsvFilesOfTheRole()
    {
        var world = await ArrangeAsync();
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var power = new PageClient(factory, world.PowerUser.DomainUsername);
        using var gm = new PageClient(factory, world.GroupManager.DomainUsername);

        var managerPage = await manager.GetPageAsync($"/Admin/Reports?site={world.Site.Id}&month=2026-11");
        var powerPage = await power.GetPageAsync($"/Admin/Reports?site={world.Site.Id}&month=2026-11");
        var gmPage = await gm.GetPageAsync("/Admin/Reports?month=2026-11"); // the only site is preselected

        Assert.Contains("November 2026", managerPage, StringComparison.Ordinal);
        Assert.Contains($"/Admin/Reports/View?site={world.Site.Id}&amp;month=2026-11", managerPage, StringComparison.Ordinal);
        foreach (var id in new[] { "open-report", "download-attendance-csv", "download-overview-csv", "contents-overview", "contents-attendance", "report-personal-data" })
        {
            Assert.Contains($"data-testid=\"{id}\"", managerPage, StringComparison.Ordinal);
        }

        Assert.Contains("data-testid=\"download-overview-csv\"", powerPage, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"download-attendance-csv\"", powerPage, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"report-personal-data\"", powerPage, StringComparison.Ordinal);
        Assert.DoesNotContain("most active users", powerPage, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"download-attendance-csv\"", gmPage, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"download-overview-csv\"", gmPage, StringComparison.Ordinal);
        Assert.Contains("for the members of your teams", gmPage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Download_ReturnsTheCsv_AndRefusesFormatsAndSitesOutsideTheRole()
    {
        var world = await ArrangeAsync();
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var power = new PageClient(factory, world.PowerUser.DomainUsername);
        using var otherManager = new PageClient(factory, world.OtherManager.DomainUsername);
        var page = await manager.GetPageAsync($"/Admin/Reports?site={world.Site.Id}&month=2026-11");
        var powerPage = await power.GetPageAsync($"/Admin/Reports?site={world.Site.Id}&month=2026-11");
        var otherPage = await otherManager.GetPageAsync("/Admin/Reports");
        (string, string)[] Fields(string format) => [("site", world.Site.Id.ToString()), ("month", "2026-11"), ("format", format)];

        var (status, body, response) = await manager.PostRawAsync("/Admin/Reports", page, Fields("AttendanceCsv"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Matches("^attendance-[a-z0-9-]+-2026-11\\.csv$", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Contains(world.Member.DomainUsername, Encoding.UTF8.GetString(body), StringComparison.Ordinal);
        response.Dispose();

        (status, _, response) = await power.PostRawAsync("/Admin/Reports", powerPage, Fields("OverviewCsv"));
        Assert.Equal(HttpStatusCode.OK, status);
        response.Dispose();

        (status, _, response) = await power.PostRawAsync("/Admin/Reports", powerPage, Fields("AttendanceCsv"));
        Assert.Equal(HttpStatusCode.Forbidden, status);
        response.Dispose();

        (status, _, response) = await otherManager.PostRawAsync("/Admin/Reports", otherPage, Fields("OverviewCsv"));
        Assert.Equal(HttpStatusCode.Forbidden, status); // tampered site id in the form
        response.Dispose();

        foreach (var bad in new[] { "Pdf", "Excel" })
        {
            var invalid = await manager.PostAsync("/Admin/Reports", page, Fields(bad));
            Assert.Equal(HttpStatusCode.OK, invalid.Status);
            Assert.Contains("data-testid=\"report-errors\"", invalid.Html, StringComparison.Ordinal);
        }

        var tooFar = await manager.PostAsync("/Admin/Reports", page, ("site", world.Site.Id.ToString()), ("month", "2099-01"), ("format", "OverviewCsv"));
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

    private static DateOnly FirstOfMonth(DateOnly day) => new(day.Year, day.Month, 1);

    [Fact]
    public async Task MailOptIn_SavesTheTickedSites_ForeignSitesAndOthersAreForbidden()
    {
        var world = await ArrangeAsync();
        var picker = $"/Admin/Reports?site={world.Site.Id}&month={LastMonth}";
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var otherManager = new PageClient(factory, world.OtherManager.DomainUsername);
        using var member = new PageClient(factory, world.Member.DomainUsername);

        var page = await manager.GetPageAsync(picker);
        Assert.Contains("data-testid=\"report-mail\"", page, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"report-mail-disabled\"", page, StringComparison.Ordinal); // off in Testing
        Assert.Contains($"value=\"{world.Site.Id}\"", page, StringComparison.Ordinal);

        var saved = await manager.PostAsync($"/Admin/Reports?handler=Mail", page,
            ("site", world.Site.Id.ToString()), ("month", LastMonth), ("mailSites", world.Site.Id.ToString()));
        Assert.Equal(HttpStatusCode.Redirect, saved.Status);
        Assert.Contains($"site={world.Site.Id}", saved.Location, StringComparison.Ordinal);
        Assert.True(await IsSubscribedAsync(world.Manager.Id, world.Site.Id));
        Assert.Contains("checked=\"checked\"", await manager.GetPageAsync(picker), StringComparison.Ordinal);

        // A manager of another site cannot subscribe to this one (tampered form), a member cannot open the page at all.
        var otherPage = await otherManager.GetPageAsync("/Admin/Reports");
        var tampered = await otherManager.PostAsync("/Admin/Reports?handler=Mail", otherPage, ("mailSites", world.Site.Id.ToString()));
        Assert.Equal(HttpStatusCode.Forbidden, tampered.Status);
        Assert.False(await IsSubscribedAsync(world.OtherManager.Id, world.Site.Id));
        var memberPost = await member.PostAsync("/Admin/Reports?handler=Mail", page, ("mailSites", world.Site.Id.ToString()));
        Assert.Equal(HttpStatusCode.Forbidden, memberPost.Status);

        // Unticking everything unsubscribes.
        var cleared = await manager.PostAsync("/Admin/Reports?handler=Mail", page, ("site", world.Site.Id.ToString()));
        Assert.Equal(HttpStatusCode.Redirect, cleared.Status);
        Assert.False(await IsSubscribedAsync(world.Manager.Id, world.Site.Id));
    }

    private async Task<bool> IsSubscribedAsync(Guid userId, Guid siteId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.ReportSubscriptions.AnyAsync(s => s.UserId == userId && s.SiteId == siteId);
    }

    private sealed record World(Site Site, List<Desk> Desks, User Manager, User Admin, User GroupManager, User PowerUser, User OtherManager, User Member);

    /// <summary>A site with team "Sales" (GroupManager: Member), a Site Manager, a Site Admin, a Power User and a manager of another site.</summary>
    private async Task<World> ArrangeAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, desks) = TestData.AddSiteWithDesks(db, 2);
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
        return new World(site, desks, manager, admin, gm, power, otherManager, member);
    }

    /// <summary>A full-day booking on <see cref="LastMonthDay"/> (in the past – arranged directly in the database).</summary>
    private async Task BookAsync(Guid deskId, Guid userId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(LastMonthDay.ToDateTime(new TimeOnly(8, 0)), Stockholm), TimeSpan.Zero);
        db.Bookings.Add(Booking.Create(deskId, userId, start, start.AddHours(9), DateTimeOffset.UtcNow.AddMonths(-2)));
        await db.SaveChangesAsync();
    }
}
