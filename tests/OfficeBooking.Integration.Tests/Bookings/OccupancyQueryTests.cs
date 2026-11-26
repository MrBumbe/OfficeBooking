using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Bookings;

/// <summary>
/// <see cref="IOccupancyQueries"/> and the "who booked" privacy rule against real PostgreSQL (T17): counting rules, the
/// site-local day, the site summary and who may see names.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class OccupancyQueryTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 2027-03-01 08:00 in Stockholm (CET, UTC+1).</summary>
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 7, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Tuesday = new(2027, 3, 2);

    private readonly FakeClock _clock = new(Now);

    [Fact]
    public async Task FloorOccupancy_CountsDesksWithBookingsOfTheDay_AndListsWhoSitsWhere()
    {
        var world = await ArrangeAsync();
        var cancelled = await AddBookingAsync(world.Desks[3], world.Carol, Tuesday, 8, 17);
        await CancelAsync(cancelled, world.Carol);
        await AddBookingAsync(world.Desks[0], world.Bob, Tuesday, 8, 12);   // D01 morning
        await AddBookingAsync(world.Desks[0], world.Carol, Tuesday, 13, 17); // D01 afternoon – still one desk
        await AddBookingAsync(world.Desks[1], world.Alice, Tuesday, 8, 17);  // D02 Alice (the viewer)
        await AddBookingAsync(world.Desks[2], world.Bob, Tuesday.AddDays(1), 8, 17); // other day

        var floor = await FloorAsync(world, world.Alice, Tuesday);

        Assert.True(floor.ShowsBookedBy);
        Assert.Equal(Tuesday, floor.Date);
        var d01 = DeskOf(floor, "D01");
        Assert.Equal(
            [(new DateTime(2027, 3, 2, 8, 0, 0), world.Bob.DisplayName), (new DateTime(2027, 3, 2, 13, 0, 0), world.Carol.DisplayName)],
            d01.Bookings.Select(b => (b.StartLocal, b.BookedBy!)));
        Assert.All(d01.Bookings, b => Assert.False(b.IsMine));
        Assert.True(Assert.Single(DeskOf(floor, "D02").Bookings).IsMine);
        Assert.Empty(DeskOf(floor, "D03").Bookings);
        Assert.Empty(DeskOf(floor, "D04").Bookings); // cancelled booking ignored

        // D05 is not bookable and unused → not part of the capacity: 2 of 4.
        Assert.Equal(4, floor.Capacity);
        Assert.Equal(2, floor.Occupied);
        Assert.Equal(50, floor.Percent);
    }

    [Fact]
    public async Task FloorOccupancy_UsesTheSiteLocalDay_AndKeepsEndedBookings()
    {
        var world = await ArrangeAsync();

        // 23:30–23:59 local on Tuesday (CET) is still Tuesday although it is 22:30 UTC.
        await using (var _ = Arrange(out var db))
        {
            db.Bookings.Add(Booking.Create(world.Desks[0].Id, world.Bob.Id,
                new DateTimeOffset(2027, 3, 2, 22, 30, 0, TimeSpan.Zero), new DateTimeOffset(2027, 3, 2, 22, 59, 0, TimeSpan.Zero), Now));
            await db.SaveChangesAsync();
        }

        Assert.Single(DeskOf(await FloorAsync(world, world.Alice, Tuesday), "D01").Bookings);
        Assert.Empty(DeskOf(await FloorAsync(world, world.Alice, Tuesday.AddDays(1)), "D01").Bookings);

        // Viewed a week later, the (ended) booking is still part of Tuesday's occupancy.
        _clock.UtcNow = Now.AddDays(7);
        Assert.Equal(1, (await FloorAsync(world, world.Alice, Tuesday)).Occupied);
    }

    [Fact]
    public async Task FloorOccupancy_NotBookableDeskWithABooking_CountsTowardsCapacity()
    {
        var world = await ArrangeAsync();
        await AddBookingAsync(world.Desks[4], world.Bob, Tuesday, 8, 17); // booked before it was switched off

        var floor = await FloorAsync(world, world.Alice, Tuesday);

        Assert.Equal(5, floor.Capacity);
        Assert.Equal(1, floor.Occupied);
        Assert.Equal(20, floor.Percent);
    }

    [Fact]
    public async Task HiddenNames_RegularUserSeesOnlyOwnBookings_SiteStaffAndGlobalAdminSeeNames()
    {
        var world = await ArrangeAsync(showBookedBy: false);
        await AddBookingAsync(world.Desks[0], world.Bob, Tuesday, 8, 17);
        await AddBookingAsync(world.Desks[1], world.Alice, Tuesday, 8, 17);

        // Forbidden: a regular user, and an admin of another site.
        foreach (var claims in new[] { Array.Empty<System.Security.Claims.Claim>(), BookingActor.AdminOf(Guid.NewGuid()) })
        {
            var hidden = await FloorAsync(world, world.Alice, Tuesday, claims);
            Assert.False(hidden.ShowsBookedBy);
            Assert.Null(Assert.Single(DeskOf(hidden, "D01").Bookings).BookedBy);
            Assert.True(Assert.Single(DeskOf(hidden, "D02").Bookings).IsMine); // own booking still marked
            Assert.Equal(2, hidden.Occupied); // occupancy itself is not secret
        }

        // Allowed: Site Manager / Site Admin of this site, Global Admin.
        foreach (var claims in new[] { BookingActor.ManagerOf(world.Site.Id), BookingActor.AdminOf(world.Site.Id), BookingActor.GlobalAdmin() })
        {
            var visible = await FloorAsync(world, world.Alice, Tuesday, claims);
            Assert.True(visible.ShowsBookedBy);
            Assert.Equal(world.Bob.DisplayName, Assert.Single(DeskOf(visible, "D01").Bookings).BookedBy);
        }
    }

    [Fact]
    public async Task DeskAvailability_FollowsThePrivacySetting()
    {
        var shown = await ArrangeAsync();
        await AddBookingAsync(shown.Desks[0], shown.Bob, Tuesday, 8, 17);
        var hidden = await ArrangeAsync(showBookedBy: false);
        await AddBookingAsync(hidden.Desks[0], hidden.Bob, Tuesday, 8, 17);
        await AddBookingAsync(hidden.Desks[1], hidden.Alice, Tuesday, 8, 17);

        var selection = new BookingSelection(Tuesday, Domain.Policies.BookingSlot.FullDay);
        Assert.Equal(shown.Bob.DisplayName, AvailabilityDesk(await AvailabilityAsync(shown, shown.Alice, selection), "D01").BookedBy);

        var user = await AvailabilityAsync(hidden, hidden.Alice, selection);
        Assert.False(user.ShowsBookedBy);
        Assert.Null(AvailabilityDesk(user, "D01").BookedBy);
        Assert.Equal(DeskStatus.Mine, AvailabilityDesk(user, "D02").Status);
        Assert.Null(AvailabilityDesk(user, "D02").BookedBy); // own desk is shown as "Yours", not by name

        var manager = await AvailabilityAsync(hidden, hidden.Alice, selection, BookingActor.ManagerOf(hidden.Site.Id));
        Assert.Equal(hidden.Bob.DisplayName, AvailabilityDesk(manager, "D01").BookedBy);
    }

    [Fact]
    public async Task SiteOccupancy_SummarizesEveryActiveFloor()
    {
        var world = await ArrangeAsync();
        Guid secondFloorId;
        await using (var _ = Arrange(out var db))
        {
            var buildingId = (await db.Floors.SingleAsync(f => f.Id == world.Area.FloorId)).BuildingId;
            var second = Floor.Create(buildingId, "Floor 2", 2);
            var area = Area.Create(second.Id, "Open space");
            var closed = Floor.Create(buildingId, "Closed floor", 3);
            var closedArea = Area.Create(closed.Id, "Closed area");
            db.AddRange(second, area, closed, closedArea);
            db.Desks.AddRange(
                Desk.Create(world.Site.Id, area.Id, "E01"), Desk.Create(world.Site.Id, area.Id, "E02"),
                Desk.Create(world.Site.Id, closedArea.Id, "Z01"));
            closed.Deactivate(Now);
            secondFloorId = second.Id;
            await db.SaveChangesAsync();
        }

        await AddBookingAsync(world.Desks[0], world.Bob, Tuesday, 8, 17);

        await using var actor = BookingActor.Act(factory, world.Alice, _clock);
        var summary = await actor.Create<OccupancyQueries>().GetSiteOccupancyAsync(world.Site.Id, Tuesday);

        Assert.NotNull(summary);
        Assert.Equal(["Floor 1", "Floor 2"], summary.Floors.Select(f => f.FloorName));
        var first = summary.Floors[0];
        Assert.Equal((4, 1, 25), (first.Capacity, first.Occupied, first.Percent));
        Assert.Equal((2, 0), (summary.Floors[1].Capacity, summary.Floors[1].Occupied));
        Assert.Equal(secondFloorId, summary.Floors[1].FloorId);
        Assert.Equal((6, 1, 17), (summary.Capacity, summary.Occupied, summary.Percent));
        Assert.Equal(new DateOnly(2027, 3, 1), summary.Today);
    }

    [Fact]
    public async Task Occupancy_DefaultsToToday_AndIsNullForInactiveLocations()
    {
        var world = await ArrangeAsync();
        await using (var actor = BookingActor.Act(factory, world.Alice, _clock))
        {
            var queries = actor.Create<OccupancyQueries>();
            Assert.Equal(new DateOnly(2027, 3, 1), (await queries.GetSiteOccupancyAsync(world.Site.Id, null))!.Date);
            Assert.Equal(new DateOnly(2027, 3, 1), (await queries.GetFloorOccupancyAsync(world.Area.FloorId, new DateOnly(1900, 1, 1)))!.Date);
            Assert.Null(await queries.GetSiteOccupancyAsync(Guid.NewGuid(), null));
        }

        await using (var _ = Arrange(out var db))
        {
            (await db.Sites.SingleAsync(s => s.Id == world.Site.Id)).Deactivate(Now);
            await db.SaveChangesAsync();
        }

        await using var later = BookingActor.Act(factory, world.Alice, _clock);
        var after = later.Create<OccupancyQueries>();
        Assert.Null(await after.GetSiteOccupancyAsync(world.Site.Id, Tuesday));
        Assert.Null(await after.GetFloorOccupancyAsync(world.Area.FloorId, Tuesday));
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Area Area, List<Desk> Desks, User Alice, User Bob, User Carol);

    /// <summary>A fresh site with desks D01–D05 (D05 not bookable) and three users.</summary>
    private async Task<World> ArrangeAsync(bool showBookedBy = true)
    {
        await using var arrange = Arrange(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 5);
        site.SetShowBookedBy(showBookedBy);
        desks[4].SetBookable(false);
        var world = new World(site, area, desks, TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db));
        await db.SaveChangesAsync();
        return world;
    }

    private async Task<FloorOccupancy> FloorAsync(World world, User viewer, DateOnly date, params System.Security.Claims.Claim[] roles)
    {
        await using var actor = BookingActor.Act(factory, viewer, _clock, roles);
        var result = await actor.Create<OccupancyQueries>().GetFloorOccupancyAsync(world.Area.FloorId, date);
        Assert.NotNull(result);
        return result;
    }

    private async Task<FloorAvailability> AvailabilityAsync(World world, User viewer, BookingSelection selection, params System.Security.Claims.Claim[] roles)
    {
        await using var actor = BookingActor.Act(factory, viewer, _clock, roles);
        var result = await actor.Create<DeskAvailabilityQueries>().GetFloorAvailabilityAsync(world.Area.FloorId, selection);
        Assert.NotNull(result);
        return result;
    }

    private static DeskOccupancy DeskOf(FloorOccupancy floor, string code) => floor.Areas.SelectMany(a => a.Desks).Single(d => d.Code == code);

    private static DeskAvailability AvailabilityDesk(FloorAvailability floor, string code) =>
        floor.Areas.SelectMany(a => a.Desks).Single(d => d.Code == code);

    /// <summary>Adds a booking from <paramref name="fromHour"/> to <paramref name="toHour"/> Stockholm time (CET).</summary>
    private async Task<Guid> AddBookingAsync(Desk desk, User user, DateOnly date, int fromHour, int toHour)
    {
        await using var arrange = Arrange(out var db);
        var day = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var booking = Booking.Create(desk.Id, user.Id, day.AddHours(fromHour - 1), day.AddHours(toHour - 1), Now);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking.Id;
    }

    private async Task CancelAsync(Guid bookingId, User by)
    {
        await using var arrange = Arrange(out var db);
        (await db.Bookings.SingleAsync(b => b.Id == bookingId)).Cancel(by.Id, Now);
        await db.SaveChangesAsync();
    }

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
