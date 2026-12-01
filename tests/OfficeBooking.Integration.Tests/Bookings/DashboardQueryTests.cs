using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Dashboard;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Bookings;

/// <summary>
/// Admin dashboard (T21, ADR-052): every figure checked against hand-counted bookings, who may see it (allowed +
/// forbidden), and "all sites" covering only the sites in the user's scope, each with its own time zone.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class DashboardQueryTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Sunday 2027-02-28 13:00 in Stockholm – the whole week after is in the future, so it can be booked.</summary>
    private static readonly DateTimeOffset Now = new(2027, 2, 28, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Monday = new(2027, 3, 1);
    private static readonly DateOnly Tuesday = new(2027, 3, 2);
    private static readonly DateOnly Wednesday = new(2027, 3, 3);
    private static readonly DateOnly Thursday = new(2027, 3, 4);
    private static readonly DateOnly Sunday = new(2027, 3, 7);
    private static readonly DateOnly NextMonday = new(2027, 3, 8);

    /// <summary>Weekdays only, so Saturday and Sunday are closed days (left out of averages).</summary>
    private static readonly BookingPolicySettings Weekdays = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: false, CancellationCutoff: null);

    private readonly FakeClock _clock = new(Now);

    [Theory]
    [InlineData("manager")]
    [InlineData("admin")]
    [InlineData("global")]
    public async Task Report_OneSite_MatchesTheBookings(string role)
    {
        var world = await ArrangeWeekAsync();
        var claims = role switch
        {
            "manager" => BookingActor.ManagerOf(world.Site.Id),
            "admin" => BookingActor.AdminOf(world.Site.Id),
            _ => BookingActor.GlobalAdmin(),
        };
        await using var viewer = Act(world.Viewer, claims);

        var result = await viewer.Create<DashboardQueries>().GetReportAsync(new DashboardFilter(world.Site.Id, Monday, Sunday));

        Assert.True(result.Succeeded);
        var report = result.Value!;
        Assert.Equal(world.Site.Name, report.SiteName);
        Assert.Equal(1, report.SiteCount);
        Assert.Equal((Monday, Sunday, 7), (report.From, report.To, report.DayCount));

        // Alice 3 + Bob 2 + 1 guest (hosted by Bob); the cancelled one and next week's one are not counted.
        Assert.Equal(6, report.Bookings);
        Assert.Equal(1, report.GuestBookings);
        Assert.Equal(1, report.CancelledBookings);
        Assert.Equal(2, report.ActiveUsers);

        // Occupied desks Mon 1, Tue 2, Wed 2, Thu 1, Fri 0 of 3 → 6 / 15 = 40 %; weekend closed.
        Assert.Equal([1, 2, 2, 1, 0, 0, 0], report.Days.Select(d => d.Occupied));
        Assert.Equal([1, 2, 2, 1, 0, 0, 0], report.Days.Select(d => d.Bookings));
        Assert.All(report.Days, d => Assert.Equal(3, d.Capacity));
        Assert.Equal([true, true, true, true, true, false, false], report.Days.Select(d => d.IsOpen));
        Assert.Equal(40, report.AveragePercent);
        Assert.Equal(Tuesday, report.Peak!.Date); // 67 %, ties with Wednesday – the earlier day wins
        Assert.Equal(67, report.Peak.Percent);

        Assert.Equal(
            [("D01", 4, 4), ("D02", 1, 1), ("D03", 1, 1)],
            report.TopDesks.Select(d => (d.Code, d.DaysUsed, d.Bookings)));
        Assert.Equal("Building · Floor 1", report.TopDesks[0].Location);

        Assert.Equal(
            [(world.Alice.DisplayName, 3, 3), (world.Bob.DisplayName, 2, 2)],
            report.TopUsers.Select(u => (u.DisplayName, u.Bookings, u.DaysBooked)));

        var floor = Assert.Single(report.Utilization);
        Assert.False(report.UtilizationBySite);
        Assert.Equal(("Building · Floor 1", 3, 6, 40, 67), (floor.Name, floor.Desks, floor.Bookings, floor.AveragePercent, floor.PeakPercent));
    }

    [Fact]
    public async Task Report_NotBookableDeskWithABooking_CountsTowardsCapacityThatDayOnly()
    {
        var world = await ArrangeWeekAsync();
        await AddAsync(db => db.Desks.Single(d => d.Id == world.Desks[2].Id).SetBookable(false));
        await using var viewer = Act(world.Viewer, BookingActor.AdminOf(world.Site.Id));

        var report = (await viewer.Create<DashboardQueries>().GetReportAsync(new DashboardFilter(world.Site.Id, Monday, Sunday))).Value!;

        // D03 (now not bookable) only had the guest on Tuesday: capacity 3 that day, 2 otherwise.
        Assert.Equal([2, 3, 2, 2, 2, 2, 2], report.Days.Select(d => d.Capacity));
        Assert.Equal(2, Assert.Single(report.Utilization).Desks);
        Assert.Equal(55, report.AveragePercent); // 6 / 11
    }

    [Fact]
    public async Task Report_SiteOutsideTheScope_IsForbidden_UnknownSiteIsNotFound()
    {
        var world = await ArrangeWeekAsync();
        await using var otherManager = Act(world.Viewer, BookingActor.ManagerOf(Guid.CreateVersion7()));
        await using var user = Act(world.Alice);

        Assert.Equal(AdminOutcome.Forbidden,
            (await otherManager.Create<DashboardQueries>().GetReportAsync(new DashboardFilter(world.Site.Id))).Outcome);
        Assert.Equal(AdminOutcome.Forbidden,
            (await user.Create<DashboardQueries>().GetReportAsync(new DashboardFilter(world.Site.Id))).Outcome);
        Assert.Equal(AdminOutcome.NotFound,
            (await otherManager.Create<DashboardQueries>().GetReportAsync(new DashboardFilter(Guid.CreateVersion7()))).Outcome);

        // "All sites" for a user without sites: an empty report, never someone else's figures.
        var empty = await user.Create<DashboardQueries>().GetReportAsync(new DashboardFilter(null, Monday, Sunday));
        Assert.True(empty.Succeeded);
        Assert.Equal((0, 0), (empty.Value!.SiteCount, empty.Value.Bookings));
    }

    [Fact]
    public async Task Report_AllSites_CoversOnlyTheUsersSites_EachInItsOwnTimeZone()
    {
        var stockholm = await ArrangeWeekAsync();
        var newYork = await ArrangeWeekAsync("America/New_York");
        var notMine = await ArrangeWeekAsync();
        Assert.NotNull(notMine);
        await using var viewer = Act(stockholm.Viewer, [.. BookingActor.AdminOf(stockholm.Site.Id), .. BookingActor.AdminOf(newYork.Site.Id)]);

        var report = (await viewer.Create<DashboardQueries>().GetReportAsync(new DashboardFilter(null, Monday, Sunday))).Value!;

        Assert.Null(report.SiteId);
        Assert.Equal(2, report.SiteCount);
        Assert.Equal(12, report.Bookings);
        Assert.Equal(2, report.CancelledBookings);
        Assert.Equal(4, report.ActiveUsers);
        // A New York full day (08–17 local) is 13–22 UTC; it still lands on the same site-local weekday.
        Assert.Equal([2, 4, 4, 2, 0, 0, 0], report.Days.Select(d => d.Occupied));
        Assert.All(report.Days, d => Assert.Equal(6, d.Capacity));
        Assert.Equal(40, report.AveragePercent);

        Assert.True(report.UtilizationBySite);
        Assert.Equal(
            new[] { stockholm.Site.Name, newYork.Site.Name }.Order(StringComparer.Ordinal),
            report.Utilization.Select(u => u.Name).Order(StringComparer.Ordinal));
        Assert.All(report.Utilization, u => Assert.Equal((3, 6, 40, 67), (u.Desks, u.Bookings, u.AveragePercent, u.PeakPercent)));
        Assert.Contains(report.TopDesks, d => d.Location == $"{newYork.Site.Name} · Building · Floor 1");
        Assert.DoesNotContain(report.TopUsers, u => u.UserId == notMine.Alice.Id);
    }

    [Fact]
    public async Task Report_DefaultPeriod_IsTheLast30DaysInTheSitesTimeZone()
    {
        var world = await ArrangeWeekAsync();
        await using var viewer = Act(world.Viewer, BookingActor.AdminOf(world.Site.Id));

        var report = (await viewer.Create<DashboardQueries>().GetReportAsync(new DashboardFilter(world.Site.Id))).Value!;

        var today = new DateOnly(2027, 2, 28);
        Assert.Equal((today.AddDays(-29), today, today), (report.From, report.To, report.Today));
        Assert.Equal(0, report.Bookings); // the week's bookings are all after today
    }

    // ---- arrange ----------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, List<Desk> Desks, User Alice, User Bob, User Manager, User Viewer);

    /// <summary>
    /// A site (3 desks, weekday policy) with: Alice D01 Mon, D01 Tue, D02 Wed; Bob D01 Wed, D01 Thu; a guest of Bob on D03
    /// Tue; Alice D02 Thu cancelled; Alice D01 next Monday (outside the week).
    /// </summary>
    private async Task<World> ArrangeWeekAsync(string timeZoneId = "Europe/Stockholm")
    {
        World world;
        {
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            var (site, _, desks) = TestData.AddSiteWithDesks(db, 3);
            if (timeZoneId != site.TimeZoneId)
            {
                site.Update(site.Name, site.Code, timeZoneId, null);
            }

            db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Weekdays));
            world = new World(site, desks, TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db));
            await db.SaveChangesAsync();
        }

        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));
        async Task<Guid> Book(User user, int desk, DateOnly day, GuestInput? guest = null)
        {
            var result = await manager.Service.CreateAsync(new(world.Desks[desk].Id, BookingRequest.FullDay(day), user.Id, guest));
            Assert.True(result.Succeeded, result.Message);
            return result.Booking!.Id;
        }

        await Book(world.Alice, 0, Monday);
        await Book(world.Alice, 0, Tuesday);
        await Book(world.Alice, 1, Wednesday);
        await Book(world.Bob, 0, Wednesday);
        await Book(world.Bob, 0, Thursday);
        await Book(world.Bob, 2, Tuesday, new GuestInput("Jane Doe", "Example Corp"));
        var cancelled = await Book(world.Alice, 1, Thursday);
        Assert.True((await manager.Service.CancelAsync(cancelled)).Succeeded);
        await Book(world.Alice, 0, NextMonday);
        return world;
    }

    private async Task AddAsync(Action<Infrastructure.Persistence.AppDbContext> change)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        change(db);
        await db.SaveChangesAsync();
    }

    private BookingActor Act(User user, params System.Security.Claims.Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);
}
