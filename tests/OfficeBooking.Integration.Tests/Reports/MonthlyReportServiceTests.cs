using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Attendance;
using OfficeBooking.Application.Admin.Dashboard;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Reports;

/// <summary>
/// Monthly report export (T29, ADR-055): which parts each role gets (overview for Power User and up, attendance site-wide
/// for Site Manager / Site Admin / Global Admin, own teams for Group Managers), forbidden formats and sites, usernames in
/// the files, and the audit entry of every export.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class MonthlyReportServiceTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 2027-02-15 in Stockholm – March 2027 is ahead and can be booked.</summary>
    private static readonly DateTimeOffset Now = new(2027, 2, 15, 9, 0, 0, TimeSpan.Zero);

    private static readonly BookingPolicySettings Weekdays = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: false, CancellationCutoff: null);

    private readonly FakeClock _clock = new(Now);

    [Theory]
    [InlineData("manager")]
    [InlineData("admin")]
    [InlineData("global")]
    public async Task SiteWideRoles_GetOverviewAndAttendanceOfTheWholeSite(string role)
    {
        var world = await ArrangeAsync();
        Claim[] claims = role switch
        {
            "manager" => BookingActor.ManagerOf(world.Site.Id),
            "admin" => BookingActor.AdminOf(world.Site.Id),
            _ => BookingActor.GlobalAdmin(),
        };
        await using var viewer = Act(world.Viewer, claims);

        var report = await BuildAsync(viewer, world);

        Assert.Equal((new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 31)), (report.From, report.To));
        Assert.True(report.IsIncomplete); // March is still ahead on 15 Feb
        Assert.Equal(3, report.Overview!.Bookings);
        Assert.True(report.Attendance!.SiteWide);
        Assert.Equal(23, report.Attendance.OpenDays); // weekdays of March 2027
        Assert.Equal([(world.Alice.Id, 2), (world.Bob.Id, 1)], report.Attendance.People.Select(p => (p.UserId, p.Days)));
        Assert.Equal(world.Alice.DomainUsername, report.UsernameOf(world.Alice.Id));
        Assert.True(report.Overview.UsersVisible);
        Assert.Equal([world.Alice.Id, world.Bob.Id], report.Overview.TopUsers.Select(u => u.UserId));
        Assert.True(report.ContainsPersonalData);
        Assert.Equal(viewer.Resolve<Application.Common.Security.ICurrentActor>().Name, report.GeneratedBy);
    }

    [Fact]
    public async Task Export_AttendanceCsv_HoldsNamesAndUsernames_AndIsAudited()
    {
        var world = await ArrangeAsync();
        await using var viewer = Act(world.Viewer, BookingActor.ManagerOf(world.Site.Id));

        var result = await Service(viewer, world).ExportAsync(new MonthlyReportRequest(world.Site.Id, 2027, 3, ReportFormat.AttendanceCsv));

        Assert.True(result.Succeeded, result.Outcome.ToString());
        var file = result.Value!;
        Assert.Equal(MonthlyReportCsv.ContentType, file.ContentType);
        Assert.Matches("^attendance-[a-z0-9-]+-2027-03\\.csv$", file.FileName);
        var text = Encoding.UTF8.GetString(file.Content);
        Assert.Contains($";2027-03;{world.Alice.DisplayName};{world.Alice.DomainUsername};Yes;Sales;2;23;", text, StringComparison.Ordinal);
        Assert.Contains($";{world.Bob.DisplayName};{world.Bob.DomainUsername};Yes;;1;23;", text, StringComparison.Ordinal);

        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var entry = await db.AuditEntries.AsNoTracking()
            .SingleAsync(e => e.Action == AuditActions.ReportExported && e.EntityId == world.Site.Id.ToString());
        Assert.Equal(("Report", world.Site.Id, world.Viewer.Id, viewer.CorrelationId), (entry.EntityType, entry.SiteId, entry.UserId, entry.CorrelationId));
        using var values = JsonDocument.Parse(entry.NewValues!);
        Assert.Equal("AttendanceCsv", values.RootElement.GetProperty("Format").GetString());
        Assert.Equal("2027-03", values.RootElement.GetProperty("Month").GetString());
        Assert.Equal("Site", values.RootElement.GetProperty("Attendance").GetString());
        Assert.Equal(2, values.RootElement.GetProperty("People").GetInt32());
    }

    [Fact]
    public async Task View_ReturnsTheReport_AndIsAuditedAsAView()
    {
        var world = await ArrangeAsync();
        await using var viewer = Act(world.Viewer, BookingActor.AdminOf(world.Site.Id));

        var result = await Service(viewer, world).ViewAsync(world.Site.Id, 2027, 3);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Value!.Attendance!.People.Count);

        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var entry = await db.AuditEntries.AsNoTracking()
            .SingleAsync(e => e.Action == AuditActions.ReportViewed && e.EntityId == world.Site.Id.ToString());
        Assert.Equal(("Report", world.Site.Id, world.Viewer.Id), (entry.EntityType, entry.SiteId, entry.UserId));
        using var values = JsonDocument.Parse(entry.NewValues!);
        Assert.Equal("Page", values.RootElement.GetProperty("Format").GetString());
        Assert.Equal(2, values.RootElement.GetProperty("People").GetInt32());
    }

    [Fact]
    public async Task PowerUser_GetsTheOverviewOnly_AttendanceCsvIsForbidden()
    {
        var world = await ArrangeAsync();
        await using var power = Act(world.Viewer, PowerUserOf(world.Site.Id));
        var service = Service(power, world);

        var report = await BuildAsync(power, world);

        Assert.Equal(3, report.Overview!.Bookings);
        Assert.Null(report.Attendance);
        Assert.False(report.Overview.UsersVisible); // site-wide figures only – no names (ADR-055)
        Assert.Empty(report.Overview.TopUsers);
        Assert.Empty(report.Usernames);
        Assert.False(report.ContainsPersonalData);
        Assert.Equal(AdminOutcome.Forbidden, (await service.ExportAsync(new(world.Site.Id, 2027, 3, ReportFormat.AttendanceCsv))).Outcome);
        Assert.True((await service.ExportAsync(new(world.Site.Id, 2027, 3, ReportFormat.OverviewCsv))).Succeeded);
        Assert.True((await service.ViewAsync(world.Site.Id, 2027, 3)).Succeeded);

        var site = Assert.Single(await service.ListSitesAsync(), s => s.Id == world.Site.Id);
        Assert.Equal((true, false, false), (site.Overview, site.Attendance, site.AttendanceSiteWide));
    }

    [Fact]
    public async Task GroupManager_GetsTheirTeamsAttendanceOnly_OverviewCsvIsForbidden()
    {
        var world = await ArrangeAsync();
        await using var gina = Act(world.Gina);
        var service = Service(gina, world);

        var report = await BuildAsync(gina, world);

        Assert.Null(report.Overview);
        Assert.False(report.Attendance!.SiteWide);
        Assert.Equal([world.Alice.Id], report.Attendance.People.Select(p => p.UserId)); // not Bob (no team)
        Assert.Equal(AdminOutcome.Forbidden, (await service.ExportAsync(new(world.Site.Id, 2027, 3, ReportFormat.OverviewCsv))).Outcome);

        var csv = await service.ExportAsync(new(world.Site.Id, 2027, 3, ReportFormat.AttendanceCsv));
        Assert.True(csv.Succeeded);
        Assert.DoesNotContain(world.Bob.DisplayName, Encoding.UTF8.GetString(csv.Value!.Content), StringComparison.Ordinal);

        var site = Assert.Single(await service.ListSitesAsync());
        Assert.Equal((world.Site.Id, false, true, false), (site.Id, site.Overview, site.Attendance, site.AttendanceSiteWide));
    }

    [Fact]
    public async Task ForbiddenUnknownAndInvalid_AreRefused_WithoutAuditEntry()
    {
        var world = await ArrangeAsync();
        await using var bob = Act(world.Bob);
        await using var otherManager = Act(world.Viewer, BookingActor.ManagerOf(world.OtherSiteId));
        await using var manager = Act(world.Viewer, BookingActor.ManagerOf(world.Site.Id));

        Assert.Equal(AdminOutcome.Forbidden, (await Service(bob, world).ViewAsync(world.Site.Id, 2027, 3)).Outcome);
        Assert.Empty(await Service(bob, world).ListSitesAsync());
        Assert.Equal(AdminOutcome.Forbidden, (await Service(otherManager, world).ExportAsync(new(world.Site.Id, 2027, 3, ReportFormat.OverviewCsv))).Outcome);
        Assert.Equal(AdminOutcome.NotFound, (await Service(manager, world).ExportAsync(new(Guid.CreateVersion7(), 2027, 3, ReportFormat.OverviewCsv))).Outcome);
        Assert.Equal(AdminOutcome.Invalid, (await Service(manager, world).ExportAsync(new(world.Site.Id, 2027, 13, ReportFormat.OverviewCsv))).Outcome);
        Assert.Equal(AdminOutcome.Invalid, (await Service(manager, world).ExportAsync(new(world.Site.Id, 2033, 3, ReportFormat.OverviewCsv))).Outcome);

        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        Assert.False(await db.AuditEntries.AnyAsync(e => e.EntityType == "Report" && e.SiteId == world.Site.Id));
    }

    private sealed record World(Site Site, Guid OtherSiteId, User Alice, User Bob, User Gina, User Viewer)
    {
        public StubDirectoryService Directory { get; } = new();
    }

    /// <summary>
    /// A weekday site with 2 desks; team "Sales" (Group Manager Gina: Alice). Bookings in March 2027: Alice Mon 1 and
    /// Tue 2, Bob (no team) Wed 3.
    /// </summary>
    private async Task<World> ArrangeAsync()
    {
        World world;
        List<Guid> deskIds;
        {
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            var (site, _, desks) = TestData.AddSiteWithDesks(db, 2);
            var (otherSite, _, _) = TestData.AddSiteWithDesks(db, 1);
            db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Weekdays));

            User Add(string name)
            {
                var user = TestData.AddUser(db);
                user.UpdateFromDirectory(user.DomainUsername, name + " " + TestData.UniqueSuffix(), null, null, Now);
                return user;
            }

            var (alice, bob, gina, viewer) = (Add("Alice"), Add("Bob"), Add("Gina"), Add("Viewer"));
            var sales = Team.Create(site.Id, gina.Id, "Sales");
            db.Teams.Add(sales);
            db.TeamMembers.Add(TeamMember.ForUser(sales, alice.Id));
            await db.SaveChangesAsync();
            world = new World(site, otherSite.Id, alice, bob, gina, viewer);
            deskIds = [.. desks.Select(d => d.Id)];
        }

        await using (var manager = Act(world.Viewer, BookingActor.ManagerOf(world.Site.Id)))
        {
            async Task Book(User user, int desk, int day)
            {
                var result = await manager.Service.CreateAsync(new(deskIds[desk], BookingRequest.FullDay(new DateOnly(2027, 3, day)), user.Id, null));
                Assert.True(result.Succeeded, result.Message);
            }

            await Book(world.Alice, 0, 1);
            await Book(world.Alice, 0, 2);
            await Book(world.Bob, 1, 3);
        }

        return world;
    }

    private static Claim[] PowerUserOf(Guid siteId) =>
        [new(AppClaimTypes.Role, AppRoles.PowerUser), new(AppClaimTypes.PowerUserSite, siteId.ToString())];

    private static MonthlyReportService Service(BookingActor actor, World world)
    {
        var attendance = actor.Create<AttendanceQueries>(new TeamMembership(actor.Resolve<IAppDbContext>(), world.Directory));
        return actor.Create<MonthlyReportService>(actor.Create<DashboardQueries>(), attendance);
    }

    private static async Task<MonthlyReport> BuildAsync(BookingActor actor, World world)
    {
        var result = await Service(actor, world).BuildAsync(world.Site.Id, 2027, 3);
        Assert.True(result.Succeeded, result.Outcome.ToString());
        return result.Value!;
    }

    private BookingActor Act(User user, params Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);
}
