using System.Globalization;
using System.Net;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Admin dashboard page (T21, ADR-052): who may open it (allowed + forbidden, also a tampered <c>site</c> value), the
/// rendered figures and the chart data block, and the admin menu entry.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class DashboardPageTests(PostgresWebApplicationFactory factory)
{
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    private static readonly DateOnly Day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Stockholm).DateTime).AddDays(2);

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task Dashboard_IsOpenToManagersAdminsAndGlobalAdmins_ForbiddenForOthers(AppRole managerRole)
    {
        var world = await ArrangeAsync(managerRole);
        var path = $"/Admin/Dashboard?site={world.Site.Id}";

        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var admin = new PageClient(factory, world.Admin.DomainUsername);
        using var global = new PageClient(factory, GlobalAdmin);
        using var otherManager = new PageClient(factory, world.OtherManager.DomainUsername);
        using var alice = new PageClient(factory, world.Alice.DomainUsername);

        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.OK, (await global.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherManager.GetAsync(path)).Status); // tampered site id
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.GetAsync("/Admin/Dashboard")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/Admin/Dashboard?site={Guid.CreateVersion7()}")).Status);

        Assert.Contains("/Admin/Dashboard", await manager.GetPageAsync("/Admin"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dashboard_ShowsTheFiguresOfThePeriod_AndTheChartData()
    {
        var world = await ArrangeAsync();
        await BookAsync(world.Desks[0].Id, world.Alice.Id, guest: null);
        await BookAsync(world.Desks[1].Id, world.Bob.Id, guest: "Jane Doe");
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        var day = Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // A single managed site is preselected – no "All sites" option needed.
        var html = await manager.GetPageAsync($"/Admin/Dashboard?from={day}&to={day}");

        Assert.Contains(world.Site.Name, html, StringComparison.Ordinal);
        Assert.DoesNotContain(">All sites<", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"kpi-bookings\">2<", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"kpi-guests\">1<", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"kpi-users\">1<", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"top-user-name\">" + world.Alice.DisplayName + "<", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Jane Doe", html, StringComparison.Ordinal); // guests are not listed
        Assert.Contains("data-testid=\"utilization-name\">Building &#xB7; Floor 1<", html, StringComparison.Ordinal);
        Assert.Contains("\"bookings\":[2]", html, StringComparison.Ordinal);
        Assert.Contains("lib/chart.js/dist/chart.umd.min", html, StringComparison.Ordinal);

        // The site has no own policy: weekends may be closed, so the average depends on the weekday of Day.
        var weekend = Day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        Assert.Contains("\"percent\":[67]", html, StringComparison.Ordinal); // 2 of 3 desks
        if (!weekend)
        {
            Assert.Contains("data-testid=\"kpi-average\">67 %<", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Dashboard_GlobalAdmin_AllSites_ListsSitesWithLinks()
    {
        await ArrangeAsync();
        using var global = new PageClient(factory, GlobalAdmin);

        var html = await global.GetPageAsync("/Admin/Dashboard");

        Assert.Contains(">All sites<", html, StringComparison.Ordinal);
        Assert.Contains("Site utilization", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"utilization-name\"", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"preset-30\"", html, StringComparison.Ordinal);
    }

    private sealed record World(Site Site, List<Desk> Desks, User Alice, User Bob, User Manager, User Admin, User OtherManager);

    private async Task<World> ArrangeAsync(AppRole managerRole = AppRole.SiteManager)
    {
        await using var arrange = Arrange(out var db);
        var (site, _, desks) = TestData.AddSiteWithDesks(db, 3);
        var (otherSite, _, _) = TestData.AddSiteWithDesks(db, 1);
        var manager = TestData.AddUser(db);
        var admin = TestData.AddUser(db);
        var otherManager = TestData.AddUser(db);
        db.UserRoleAssignments.AddRange(
            UserRoleAssignment.GrantSiteRole(manager.Id, managerRole, site.Id),
            UserRoleAssignment.GrantSiteAdmin(admin.Id, site.Id),
            UserRoleAssignment.GrantSiteRole(otherManager.Id, managerRole, otherSite.Id));
        var world = new World(site, desks, TestData.AddUser(db), TestData.AddUser(db), manager, admin, otherManager);
        await db.SaveChangesAsync();
        return world;
    }

    private async Task BookAsync(Guid deskId, Guid userId, string? guest)
    {
        await using var arrange = Arrange(out var db);
        var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(Day.ToDateTime(new TimeOnly(8, 0)), Stockholm), TimeSpan.Zero);
        var end = start.AddHours(9);
        db.Bookings.Add(guest is null
            ? Booking.Create(deskId, userId, start, end, DateTimeOffset.UtcNow)
            : Booking.CreateForGuest(deskId, userId, guest, null, start, end, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
    }

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
