using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Bookings;

/// <summary>
/// <see cref="IMyBookingsQueries"/> against real PostgreSQL (T16): upcoming vs history, only own bookings, the
/// cancellation-cutoff flag (owner vs manager), paging, and the reschedule view of the availability grid.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class MyBookingsQueryTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 2027-03-01 08:00 in Stockholm (CET, UTC+1).</summary>
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 7, 0, 0, TimeSpan.Zero);

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    private readonly FakeClock _clock = new(Now);

    [Fact]
    public async Task Upcoming_AndHistory_SplitByStateAndAreOrdered()
    {
        var world = await ArrangeAsync();
        var later = await AddBookingAsync(world.Desks[0], world.Alice, new DateOnly(2027, 3, 4), 8, 17);
        var soon = await AddBookingAsync(world.Desks[1], world.Alice, new DateOnly(2027, 3, 2), 8, 12);
        var ongoing = await AddBookingAsync(world.Desks[1], world.Alice, new DateOnly(2027, 3, 1), 8, 17, createdAt: Now.AddDays(-1));
        var cancelled = await AddBookingAsync(world.Desks[0], world.Alice, new DateOnly(2027, 3, 3), 8, 17);
        var ended = await AddBookingAsync(world.Desks[0], world.Alice, new DateOnly(2027, 2, 26), 8, 17, createdAt: Now.AddDays(-5));
        await AddBookingAsync(world.Desks[0], world.Bob, new DateOnly(2027, 3, 5), 8, 17); // someone else's
        await CancelAsync(cancelled, world.Alice.Id);
        _clock.UtcNow = Now.AddHours(1); // 09:00 local: "ongoing" has started

        var upcoming = await GetAsync(world.Alice, MyBookingsTab.Upcoming);
        var history = await GetAsync(world.Alice, MyBookingsTab.History);

        Assert.Equal([ongoing, soon, later], upcoming.Items.Select(i => i.Id));
        Assert.Equal(MyBookingState.InProgress, upcoming.Items[0].State);
        Assert.Equal(MyBookingState.Upcoming, upcoming.Items[1].State);
        Assert.Equal(3, upcoming.UpcomingCount);
        Assert.Equal(2, upcoming.HistoryCount);

        Assert.Equal([cancelled, ended], history.Items.Select(i => i.Id)); // most recent first
        Assert.Equal(MyBookingState.Cancelled, history.Items[0].State);
        Assert.False(history.Items[0].CancelledByOther);
        Assert.NotNull(history.Items[0].CancelledLocal);
        Assert.Equal(MyBookingState.Completed, history.Items[1].State);
        Assert.All(history.Items, i => Assert.False(i.CanChange));
    }

    [Fact]
    public async Task Item_HasLocationAndSiteLocalTimes()
    {
        var world = await ArrangeAsync();
        await AddBookingAsync(world.Desks[0], world.Alice, new DateOnly(2027, 3, 2), 8, 12);

        var item = Assert.Single((await GetAsync(world.Alice, MyBookingsTab.Upcoming)).Items);

        Assert.Equal("D01", item.DeskCode);
        Assert.Equal("Area", item.AreaName);
        Assert.Equal("Floor 1", item.FloorName);
        Assert.Equal("Building", item.BuildingName);
        Assert.Equal(world.Site.Name, item.SiteName);
        Assert.Equal(world.Area.FloorId, item.FloorId);
        Assert.Equal(new DateTime(2027, 3, 2, 8, 0, 0), item.StartLocal);
        Assert.Equal(new DateTime(2027, 3, 2, 12, 0, 0), item.EndLocal);
        Assert.True(item.CanChange);
        Assert.NotEmpty(item.RowVersion);
    }

    [Fact]
    public async Task CancelledByAManager_IsMarked()
    {
        var world = await ArrangeAsync();
        var booking = await AddBookingAsync(world.Desks[0], world.Alice, new DateOnly(2027, 3, 2), 8, 17);
        await CancelAsync(booking, world.Bob.Id);

        var item = Assert.Single((await GetAsync(world.Alice, MyBookingsTab.History)).Items);

        Assert.True(item.CancelledByOther);
    }

    [Fact]
    public async Task CutoffPassed_BlocksTheOwner_ButNotAManagerOfTheSite()
    {
        var world = await ArrangeAsync(Open with { CancellationCutoff = TimeSpan.FromHours(48) });
        await AddBookingAsync(world.Desks[0], world.Alice, new DateOnly(2027, 3, 2), 8, 17); // 25 h ahead
        await AddBookingAsync(world.Desks[1], world.Alice, new DateOnly(2027, 3, 10), 8, 17);

        var owner = (await GetAsync(world.Alice, MyBookingsTab.Upcoming)).Items;
        Assert.False(owner[0].CanChange);
        Assert.Equal("Bookings must be cancelled at least 48 h before they start.", owner[0].ChangeBlockedReason);
        Assert.True(owner[1].CanChange);

        var asManager = (await GetAsync(world.Alice, MyBookingsTab.Upcoming, BookingActor.ManagerOf(world.Site.Id))).Items;
        Assert.All(asManager, i => Assert.True(i.CanChange));
    }

    [Fact]
    public async Task GetBooking_ReturnsOnlyOwnBookings()
    {
        var world = await ArrangeAsync();
        var aliceBooking = await AddBookingAsync(world.Desks[0], world.Alice, new DateOnly(2027, 3, 2), 8, 12);

        await using (var alice = BookingActor.Act(factory, world.Alice, _clock))
        {
            var details = await alice.Create<MyBookingsQueries>().GetBookingAsync(aliceBooking);
            Assert.NotNull(details);
            Assert.Equal(BookingRequest.Morning(new DateOnly(2027, 3, 2)), details.CurrentRequest);
        }

        // Not even a Global Admin sees someone else's booking through "my bookings".
        await using var bob = BookingActor.Act(factory, world.Bob, _clock, BookingActor.GlobalAdmin());
        Assert.Null(await bob.Create<MyBookingsQueries>().GetBookingAsync(aliceBooking));
        Assert.Empty((await bob.Create<MyBookingsQueries>().GetAsync(MyBookingsTab.Upcoming)).Items);
    }

    [Fact]
    public async Task History_IsPaged()
    {
        var world = await ArrangeAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < MyBookingsQueries.PageSize + 3; i++)
        {
            var id = await AddBookingAsync(world.Desks[0], world.Alice, new DateOnly(2027, 3, 2).AddDays(i), 8, 17);
            await CancelAsync(id, world.Alice.Id);
            ids.Add(id);
        }

        var first = await GetAsync(world.Alice, MyBookingsTab.History);
        var second = await GetAsync(world.Alice, MyBookingsTab.History, page: 2);
        var beyond = await GetAsync(world.Alice, MyBookingsTab.History, page: 99);

        Assert.Equal(MyBookingsQueries.PageSize, first.Items.Count);
        Assert.Equal(2, first.PageCount);
        Assert.Equal(3, second.Items.Count);
        Assert.Equal(2, beyond.Page); // clamped
        Assert.Equal(ids.AsEnumerable().Reverse(), first.Items.Concat(second.Items).Select(i => i.Id));
    }

    [Fact]
    public async Task Availability_IgnoringTheBookingBeingMoved_ShowsItsDeskFree()
    {
        var world = await ArrangeAsync(Open with { MaxActiveBookingsPerUser = 1 });
        var day = new DateOnly(2027, 3, 2);
        var booking = await AddBookingAsync(world.Desks[0], world.Alice, day, 8, 17);
        var bobs = await AddBookingAsync(world.Desks[1], world.Bob, day, 8, 17);

        await using var alice = BookingActor.Act(factory, world.Alice, _clock);
        var queries = alice.Create<DeskAvailabilityQueries>();
        var plain = await queries.GetFloorAvailabilityAsync(world.Area.FloorId, new BookingSelection(day, BookingSlot.FullDay));
        var moving = await queries.GetFloorAvailabilityAsync(world.Area.FloorId, new BookingSelection(day, BookingSlot.FullDay, IgnoreBookingId: booking));
        var tampered = await queries.GetFloorAvailabilityAsync(world.Area.FloorId, new BookingSelection(day, BookingSlot.FullDay, IgnoreBookingId: bobs));

        Assert.Equal(DeskStatus.Mine, StatusOf(plain!, "D01"));
        Assert.NotNull(plain!.OwnOverlappingBooking);
        Assert.Contains(plain.Violations, v => v.Code == PolicyViolationCode.TooManyActiveBookings);

        Assert.Equal(DeskStatus.Free, StatusOf(moving!, "D01"));
        Assert.Null(moving!.OwnOverlappingBooking);
        Assert.True(moving.CanBook); // the moved booking does not count towards the limit

        Assert.Equal(DeskStatus.Booked, StatusOf(tampered!, "D02")); // someone else's booking is never ignored
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Area Area, List<Desk> Desks, User Alice, User Bob);

    private async Task<World> ArrangeAsync(BookingPolicySettings? policy = null)
    {
        await using var arrange = Arrange(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 3);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, policy ?? Open));
        var world = new World(site, area, desks, TestData.AddUser(db), TestData.AddUser(db));
        await db.SaveChangesAsync();
        return world;
    }

    private async Task<MyBookingsList> GetAsync(User user, MyBookingsTab tab, System.Security.Claims.Claim[]? roles = null, int page = 1)
    {
        await using var actor = BookingActor.Act(factory, user, _clock, roles ?? []);
        return await actor.Create<MyBookingsQueries>().GetAsync(tab, page);
    }

    private static DeskStatus StatusOf(FloorAvailability availability, string code) =>
        availability.Areas.SelectMany(a => a.Desks).Single(d => d.Code == code).Status;

    /// <summary>Adds an active booking from <paramref name="fromHour"/> to <paramref name="toHour"/> Stockholm time (CET).</summary>
    private async Task<Guid> AddBookingAsync(Desk desk, User user, DateOnly date, int fromHour, int toHour, DateTimeOffset? createdAt = null)
    {
        await using var arrange = Arrange(out var db);
        var day = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var booking = Booking.Create(desk.Id, user.Id, day.AddHours(fromHour - 1), day.AddHours(toHour - 1), createdAt ?? Now);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking.Id;
    }

    private async Task CancelAsync(Guid bookingId, Guid byUserId)
    {
        await using var arrange = Arrange(out var db);
        (await db.Bookings.SingleAsync(b => b.Id == bookingId)).Cancel(byUserId, Now);
        await db.SaveChangesAsync();
    }

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
