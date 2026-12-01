using System.Globalization;
using System.Net;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Attendance page (T28, ADR-054): who may open it (allowed + forbidden, also tampered <c>site</c>/<c>team</c> values),
/// what each role sees, the admin menu entry and the link from the team page.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class AttendancePageTests(PostgresWebApplicationFactory factory)
{
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    private static readonly DateOnly Day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Stockholm).DateTime).AddDays(2);

    private static readonly string Period =
        $"from={Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&to={Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    [Fact]
    public async Task Attendance_IsOpenToSiteManagersAdminsGlobalAdminsAndGroupManagers_ForbiddenForOthers()
    {
        var world = await ArrangeAsync();
        var path = $"/Admin/Attendance?site={world.Site.Id}";

        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var admin = new PageClient(factory, world.Admin.DomainUsername);
        using var global = new PageClient(factory, GlobalAdmin);
        using var gm = new PageClient(factory, world.GroupManager.DomainUsername);
        using var power = new PageClient(factory, world.PowerUser.DomainUsername);
        using var otherManager = new PageClient(factory, world.OtherManager.DomainUsername);
        using var member = new PageClient(factory, world.Member.DomainUsername);

        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.OK, (await global.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.OK, (await gm.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await power.GetAsync(path)).Status);           // dashboard only
        Assert.Equal(HttpStatusCode.Forbidden, (await power.GetAsync("/Admin/Attendance")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherManager.GetAsync(path)).Status);    // tampered site id
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/Admin/Attendance?site={Guid.CreateVersion7()}")).Status);

        // A Group Manager asking for another manager's team on the same site.
        Assert.Equal(HttpStatusCode.Forbidden, (await gm.GetAsync($"{path}&team={world.OtherTeamId}")).Status);
    }

    [Fact]
    public async Task Attendance_SiteWide_ListsBookersAndTeamMembers_GroupManagerOnlyTheirTeam()
    {
        var world = await ArrangeAsync();
        await BookAsync(world.Desks[0].Id, world.Member.Id);
        await BookAsync(world.Desks[1].Id, world.Outsider.Id);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var gm = new PageClient(factory, world.GroupManager.DomainUsername);

        var siteWide = await manager.GetPageAsync($"/Admin/Attendance?site={world.Site.Id}&{Period}");
        var team = await gm.GetPageAsync($"/Admin/Attendance?{Period}"); // the only site is preselected

        Assert.Contains("data-testid=\"person-name\">" + world.Member.DisplayName + "<", siteWide, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"person-name\">" + world.Outsider.DisplayName + "<", siteWide, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"person-name\">" + world.Idle.DisplayName + "<", siteWide, StringComparison.Ordinal); // team member, no bookings
        Assert.Matches("data-testid=\"team-row-name\"[^>]*>Sales<", siteWide);
        Assert.Matches("data-testid=\"team-row-name\"[^>]*>Support<", siteWide);
        Assert.Contains("data-testid=\"kpi-people\">3<", siteWide, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"kpi-none\">1<", siteWide, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"multi-team-marker\"", siteWide, StringComparison.Ordinal); // Idle is in both teams

        Assert.Contains("data-testid=\"person-name\">" + world.Member.DisplayName + "<", team, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Outsider.DisplayName, team, StringComparison.Ordinal);
        Assert.Matches("data-testid=\"team-row-name\"[^>]*>Sales<", team);
        Assert.DoesNotMatch("data-testid=\"team-row-name\"[^>]*>Support<", team);
        Assert.Contains("All my teams", team, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"kpi-people\">2<", team, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Menu_ShowsAttendance_ToSiteManagersAndGroupManagers_NotToPowerUsers_AndTheTeamPageLinksToIt()
    {
        var world = await ArrangeAsync();
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var gm = new PageClient(factory, world.GroupManager.DomainUsername);
        using var power = new PageClient(factory, world.PowerUser.DomainUsername);
        using var powerAndGm = new PageClient(factory, world.PowerUserWithTeam.DomainUsername);

        Assert.Contains("/Admin/Attendance", await manager.GetPageAsync("/Admin"), StringComparison.Ordinal);
        Assert.Contains("/Admin/Attendance", await gm.GetPageAsync("/Admin"), StringComparison.Ordinal);
        Assert.DoesNotContain("/Admin/Attendance", await power.GetPageAsync("/Admin"), StringComparison.Ordinal);
        Assert.Contains("/Admin/Attendance", await powerAndGm.GetPageAsync("/Admin"), StringComparison.Ordinal);

        var teamPage = await gm.GetPageAsync($"/Admin/Teams/{world.TeamId}");
        Assert.Contains($"/Admin/Attendance?site={world.Site.Id}&amp;team={world.TeamId}", teamPage, StringComparison.Ordinal);
    }

    private sealed record World(
        Site Site, List<Desk> Desks, Guid TeamId, Guid OtherTeamId,
        User Manager, User Admin, User GroupManager, User PowerUser, User PowerUserWithTeam, User OtherManager,
        User Member, User Idle, User Outsider);

    /// <summary>
    /// A site (weekends open) with team "Sales" (GroupManager: Member, Idle) and "Support" (PowerUserWithTeam: Idle),
    /// a Site Manager, a Site Admin, a Power User and a manager of another site.
    /// </summary>
    private async Task<World> ArrangeAsync()
    {
        await using var arrange = Arrange(out var db);
        var (site, _, desks) = TestData.AddSiteWithDesks(db, 3);
        var (otherSite, _, _) = TestData.AddSiteWithDesks(db, 1);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, new BookingPolicySettings(
            BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
            MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null)));
        var (manager, admin, gm, power, powerAndGm, otherManager, member, idle, outsider) = (
            TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db),
            TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db));
        db.UserRoleAssignments.AddRange(
            UserRoleAssignment.GrantSiteRole(manager.Id, AppRole.SiteManager, site.Id),
            UserRoleAssignment.GrantSiteAdmin(admin.Id, site.Id),
            UserRoleAssignment.GrantSiteRole(power.Id, AppRole.PowerUser, site.Id),
            UserRoleAssignment.GrantSiteRole(powerAndGm.Id, AppRole.PowerUser, site.Id),
            UserRoleAssignment.GrantSiteRole(otherManager.Id, AppRole.SiteManager, otherSite.Id));
        var sales = Team.Create(site.Id, gm.Id, "Sales");
        var support = Team.Create(site.Id, powerAndGm.Id, "Support");
        db.Teams.AddRange(sales, support);
        db.TeamMembers.AddRange(TeamMember.ForUser(sales, member.Id), TeamMember.ForUser(sales, idle.Id), TeamMember.ForUser(support, idle.Id));
        await db.SaveChangesAsync();
        return new World(site, desks, sales.Id, support.Id, manager, admin, gm, power, powerAndGm, otherManager, member, idle, outsider);
    }

    private async Task BookAsync(Guid deskId, Guid userId)
    {
        await using var arrange = Arrange(out var db);
        var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(Day.ToDateTime(new TimeOnly(8, 0)), Stockholm), TimeSpan.Zero);
        db.Bookings.Add(Booking.Create(deskId, userId, start, start.AddHours(9), DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
    }

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
