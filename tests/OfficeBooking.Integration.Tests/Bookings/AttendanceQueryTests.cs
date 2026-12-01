using System.Security.Claims;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Attendance;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Bookings;

/// <summary>
/// Attendance statistics (T28, ADR-053, ADR-054): every figure checked against hand-counted bookings (two months, closed
/// days, cancelled and guest bookings, another site), a user in two teams, AD group members, and who may see what –
/// whole site for Site Managers / Site Admins / Global Admins, own teams for Group Managers, nothing for Power Users and
/// regular users.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class AttendanceQueryTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Sunday 2027-03-21 13:00 in Stockholm – the whole period is ahead, so it can be booked.</summary>
    private static readonly DateTimeOffset Now = new(2027, 3, 21, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Two weeks Mon 22 Mar – Sun 4 Apr 2027: 10 open weekdays (8 in March, 2 in April), weekends closed.</summary>
    private static readonly DateOnly From = new(2027, 3, 22);

    private static readonly DateOnly To = new(2027, 4, 4);

    private static readonly BookingPolicySettings Weekdays = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: false, CancellationCutoff: null);

    private readonly FakeClock _clock = new(Now);

    [Theory]
    [InlineData("manager")]
    [InlineData("admin")]
    [InlineData("global")]
    public async Task SiteWide_CountsBookedOpenDays_PerPersonTeamAndMonth(string role)
    {
        var world = await ArrangeAsync();
        var claims = role switch
        {
            "manager" => BookingActor.ManagerOf(world.Site.Id),
            "admin" => BookingActor.AdminOf(world.Site.Id),
            _ => BookingActor.GlobalAdmin(),
        };
        await using var viewer = Act(world.Viewer, claims);

        var report = await ReportAsync(viewer, world, new AttendanceFilter(world.Site.Id, From, To));

        Assert.True(report.SiteWide);
        Assert.Equal((From, To, 10, 10), (report.From, report.To, report.OpenDays, report.FutureOpenDays));
        Assert.Equal([(3, 8), (4, 2)], report.Months.Select(m => (m.Month, m.OpenDays)));
        Assert.True(report.Months.All(m => m.IsPartial));

        // Everyone who booked (Alice, Bob, Carol, Erin) plus every team member (Dave) – each once.
        Assert.Equal(
            [
                ("Alice", 3, 30, AttendanceLevel.Normal, new[] { 2, 1 }),
                ("Bob", 1, 10, AttendanceLevel.Few, new[] { 1, 0 }),   // cancelled + guest bookings not counted
                ("Carol", 1, 10, AttendanceLevel.Few, new[] { 0, 1 }), // the Saturday booking is on a closed day
                ("Dave", 0, 0, AttendanceLevel.None, new[] { 0, 0 }),
                ("Erin", 4, 40, AttendanceLevel.Normal, new[] { 4, 0 }), // via the AD group
            ],
            report.People.Select(p => (Short(world, p.UserId), p.Days, p.Percent, p.Level, p.DaysPerMonth.ToArray())));
        Assert.Equal(["Project", "Sales"], Person(report, world.Bob).Teams);
        Assert.Empty(Person(report, world.Carol).Teams);

        // Totals: 9 booked days of 5 × 10 open days; per month 7 / 40 and 2 / 10.
        Assert.Equal((5, 9, 1.8, 18, 2, 1), (report.Total.People, report.Total.Days, report.Total.AverageDays, report.Total.Percent, report.Total.Few, report.Total.None));
        Assert.Equal([18, 20], report.Total.MonthPercents);
        Assert.Equal(["Dave", "Bob", "Carol"], report.LowAttendance.Select(p => Short(world, p.UserId)));

        // Teams: Bob counts in both.
        Assert.Equal(
            [("Project", 3, 5, 1.7, 17, 1, 1), ("Sales", 2, 4, 2.0, 20, 1, 0)],
            report.Teams.Select(t => (t.Name!, t.People, t.Days, t.AverageDays, t.Percent, t.Few, t.None)));
        Assert.Equal(world.Gina.DisplayName, report.Teams.Single(t => t.Name == "Sales").ManagerName);
        Assert.Empty(report.UnresolvedGroups);
    }

    [Fact]
    public async Task SiteWide_FilteredToATeam_ShowsItsMembersOnly()
    {
        var world = await ArrangeAsync();
        await using var viewer = Act(world.Viewer, BookingActor.ManagerOf(world.Site.Id));

        var report = await ReportAsync(viewer, world, new AttendanceFilter(world.Site.Id, From, To, world.ProjectId));

        Assert.Equal((world.ProjectId, "Project"), (report.TeamId, report.TeamName));
        Assert.Equal(["Bob", "Dave", "Erin"], report.People.Select(p => Short(world, p.UserId)));
        Assert.Equal((3, 5, 17), (report.Total.People, report.Total.Days, report.Total.Percent));
        Assert.Equal([21, 0], report.Total.MonthPercents); // 5 / 24 in March, 0 / 6 in April
    }

    [Fact]
    public async Task GroupManager_SeesOwnTeamOnly_OtherTeamsAndSitesAreForbidden()
    {
        var world = await ArrangeAsync();
        await using var gina = Act(world.Gina);

        var report = await ReportAsync(gina, world, new AttendanceFilter(world.Site.Id, From, To));

        Assert.False(report.SiteWide);
        Assert.Equal(["Sales"], report.Teams.Select(t => t.Name));
        Assert.Equal(["Alice", "Bob"], report.People.Select(p => Short(world, p.UserId))); // not Carol, Dave or Erin
        Assert.Equal((2, 4, 20), (report.Total.People, report.Total.Days, report.Total.Percent));
        Assert.Equal(["Project", "Sales"], Person(report, world.Bob).Teams); // "member of 2 teams"

        var queries = Queries(gina, world);
        Assert.True((await queries.GetReportAsync(new AttendanceFilter(world.Site.Id, From, To, world.SalesId))).Succeeded);
        Assert.Equal(AdminOutcome.Forbidden, (await queries.GetReportAsync(new AttendanceFilter(world.Site.Id, From, To, world.ProjectId))).Outcome);
        Assert.Equal(AdminOutcome.NotFound, (await queries.GetReportAsync(new AttendanceFilter(world.Site.Id, From, To, Guid.CreateVersion7()))).Outcome);
        Assert.Equal(AdminOutcome.Forbidden, (await queries.GetReportAsync(new AttendanceFilter(world.OtherSiteId, From, To))).Outcome);

        var site = Assert.Single(await queries.ListSitesAsync());
        Assert.Equal((world.Site.Id, false), (site.Id, site.SiteWide));
    }

    [Fact]
    public async Task GroupManager_WithAdGroupMembers_CountsThem()
    {
        var world = await ArrangeAsync();
        await using var hank = Act(world.Hank);

        var report = await ReportAsync(hank, world, new AttendanceFilter(world.Site.Id, From, To));

        Assert.Equal(["Bob", "Dave", "Erin"], report.People.Select(p => Short(world, p.UserId)));
        Assert.Equal(4, Person(report, world.Erin).Days);
    }

    [Fact]
    public async Task DirectoryUnavailable_NamesTheGroup_AndKeepsDirectMembers()
    {
        var world = await ArrangeAsync();
        await using var viewer = Act(world.Viewer, BookingActor.ManagerOf(world.Site.Id));
        var down = new StubDirectoryService { MembersUnavailable = true };

        var report = (await Queries(viewer, world, down).GetReportAsync(new AttendanceFilter(world.Site.Id, From, To, world.ProjectId))).Value!;

        Assert.Equal([world.Group], report.UnresolvedGroups);
        Assert.Equal(["Dave"], report.People.Select(p => Short(world, p.UserId)));
    }

    [Fact]
    public async Task PowerUsersRegularUsersAndOtherSitesManagers_AreForbidden_UnknownSiteIsNotFound()
    {
        var world = await ArrangeAsync();
        Claim[] powerUser = [new(AppClaimTypes.Role, AppRoles.PowerUser), new(AppClaimTypes.PowerUserSite, world.Site.Id.ToString())];
        await using var power = Act(world.Viewer, powerUser);
        await using var otherManager = Act(world.Carol, BookingActor.ManagerOf(world.OtherSiteId));
        await using var alice = Act(world.Alice);

        foreach (var actor in new[] { power, otherManager, alice })
        {
            Assert.Equal(AdminOutcome.Forbidden, (await Queries(actor, world).GetReportAsync(new AttendanceFilter(world.Site.Id))).Outcome);
        }

        Assert.Empty(await Queries(power, world).ListSitesAsync());
        Assert.Empty(await Queries(alice, world).ListSitesAsync());
        Assert.Equal(AdminOutcome.NotFound, (await Queries(otherManager, world).GetReportAsync(new AttendanceFilter(Guid.CreateVersion7()))).Outcome);

        var managed = Assert.Single(await Queries(otherManager, world).ListSitesAsync());
        Assert.Equal((world.OtherSiteId, true), (managed.Id, managed.SiteWide));
    }

    [Fact]
    public async Task DefaultPeriod_IsThreeWholeMonths_InTheSitesTimeZone()
    {
        var world = await ArrangeAsync();
        await using var viewer = Act(world.Viewer, BookingActor.AdminOf(world.Site.Id));

        var report = await ReportAsync(viewer, world, new AttendanceFilter(world.Site.Id));

        Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 3, 31), new DateOnly(2027, 3, 21)), (report.From, report.To, report.Today));
        Assert.Equal([1, 2, 3], report.Months.Select(m => m.Month));
        Assert.DoesNotContain(report.Months, m => m.IsPartial);
        Assert.Equal(64, report.OpenDays); // Jan 21 + Feb 20 + Mar 23 weekdays
        Assert.Equal(8, report.FutureOpenDays); // 22–31 March
    }

    // ---- arrange ----------------------------------------------------------------------------------------------------

    private sealed record World(
        Site Site, Guid OtherSiteId, Guid SalesId, Guid ProjectId, string Group,
        User Alice, User Bob, User Carol, User Dave, User Erin, User Gina, User Hank, User Viewer)
    {
        public StubDirectoryService Directory { get; } = new();

        /// <summary>The site's 4 desks, then the other site's desk.</summary>
        public List<Guid> DeskIds { get; } = [];
    }

    /// <summary>
    /// A site with 4 desks and a weekday policy. Teams: "Sales" (Group Manager Gina: Alice, Bob) and "Project" (Group
    /// Manager Hank: Dave directly, Bob and Erin through an AD group). Bookings: Alice Mon 29, Tue 30 Mar, Thu 1 Apr (and
    /// one on another site); Bob Wed 31 Mar, a cancelled Fri 2 Apr and a guest on Thu 1 Apr; Carol Fri 2 Apr and Sat
    /// 3 Apr (booked while weekends were allowed); Erin Mon 22 – Thu 25 Mar; Dave none.
    /// </summary>
    private async Task<World> ArrangeAsync()
    {
        World world;
        BookingPolicy policy;
        {
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            var (site, _, desks) = TestData.AddSiteWithDesks(db, 4);
            var (otherSite, _, _) = TestData.AddSiteWithDesks(db, 1);
            policy = BookingPolicy.CreateForSite(site.Id, Weekdays with { AllowWeekends = true });
            db.BookingPolicies.Add(policy);
            db.BookingPolicies.Add(BookingPolicy.CreateForSite(otherSite.Id, Weekdays));

            User Add(string name)
            {
                var user = TestData.AddUser(db);
                user.UpdateFromDirectory(user.DomainUsername, name + " " + TestData.UniqueSuffix(), null, null, Now);
                return user;
            }

            var (alice, bob, carol, dave, erin, gina, hank, viewer) =
                (Add("Alice"), Add("Bob"), Add("Carol"), Add("Dave"), Add("Erin"), Add("Gina"), Add("Hank"), Add("Viewer"));
            var group = "OB-T28-" + TestData.UniqueSuffix();
            var sales = Team.Create(site.Id, gina.Id, "Sales");
            var project = Team.Create(site.Id, hank.Id, "Project");
            db.Teams.AddRange(sales, project);
            db.TeamMembers.AddRange(
                TeamMember.ForUser(sales, alice.Id), TeamMember.ForUser(sales, bob.Id),
                TeamMember.ForUser(project, dave.Id), TeamMember.ForGroup(project, group));
            await db.SaveChangesAsync();

            world = new World(site, otherSite.Id, sales.Id, project.Id, group, alice, bob, carol, dave, erin, gina, hank, viewer);
            world.Directory.SetGroups(bob.ObjectSid, group);
            world.Directory.SetGroups(erin.ObjectSid, group);
            desks.ForEach(d => world.DeskIds.Add(d.Id));
            world.DeskIds.Add(db.Desks.Local.Single(d => d.SiteId == otherSite.Id).Id);
        }

        await using (var manager = Act(world.Viewer, [.. BookingActor.ManagerOf(world.Site.Id), .. BookingActor.ManagerOf(world.OtherSiteId)]))
        {
            async Task<Guid> Book(User user, int desk, int month, int day, GuestInput? guest = null)
            {
                var result = await manager.Service.CreateAsync(new(world.DeskIds[desk], BookingRequest.FullDay(new DateOnly(2027, month, day)), user.Id, guest));
                Assert.True(result.Succeeded, result.Message);
                return result.Booking!.Id;
            }

            await Book(world.Alice, 0, 3, 29);
            await Book(world.Alice, 0, 3, 30);
            await Book(world.Alice, 0, 4, 1);
            await Book(world.Alice, 4, 3, 23); // other site
            await Book(world.Bob, 1, 3, 31);
            await Book(world.Bob, 1, 4, 1, new GuestInput("Jane Doe"));
            Assert.True((await manager.Service.CancelAsync(await Book(world.Bob, 1, 4, 2))).Succeeded);
            await Book(world.Carol, 2, 4, 2);
            await Book(world.Carol, 2, 4, 3); // Saturday
            for (var day = 22; day <= 25; day++)
            {
                await Book(world.Erin, 3, 3, day);
            }
        }

        // Weekends closed from now on: Carol's Saturday no longer counts.
        {
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            db.BookingPolicies.Single(p => p.Id == policy.Id).Update(Weekdays);
            await db.SaveChangesAsync();
        }

        return world;
    }

    private static string Short(World world, Guid userId) =>
        new[] { world.Alice, world.Bob, world.Carol, world.Dave, world.Erin, world.Gina, world.Hank, world.Viewer }
            .Single(u => u.Id == userId).DisplayName.Split(' ')[0];

    private static AttendancePerson Person(AttendanceReport report, User user) => report.People.Single(p => p.UserId == user.Id);

    private static AttendanceQueries Queries(BookingActor actor, World world, StubDirectoryService? directory = null) =>
        actor.Create<AttendanceQueries>(new TeamMembership(actor.Resolve<IAppDbContext>(), directory ?? world.Directory));

    private static async Task<AttendanceReport> ReportAsync(BookingActor actor, World world, AttendanceFilter filter)
    {
        var result = await Queries(actor, world).GetReportAsync(filter);
        Assert.True(result.Succeeded, result.Outcome.ToString());
        return result.Value!;
    }

    private BookingActor Act(User user, params Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);
}
