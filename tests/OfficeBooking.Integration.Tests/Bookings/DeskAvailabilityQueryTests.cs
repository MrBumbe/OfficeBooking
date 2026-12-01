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
/// <see cref="IDeskAvailabilityQueries"/> against real PostgreSQL (T15): desk statuses per slot, the location tree,
/// inactive locations and policy feedback.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class DeskAvailabilityQueryTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 2027-03-01 08:00 in Stockholm (CET, UTC+1).</summary>
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 7, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Tuesday = new(2027, 3, 2);

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    private readonly FakeClock _clock = new(Now);

    [Fact]
    public async Task FloorAvailability_ShowsFreeBookedMineAndUnavailable()
    {
        var world = await ArrangeAsync();
        await AddBookingAsync(world.Desks[0], world.Bob, Tuesday, 8, 12);   // Bob, morning
        await AddBookingAsync(world.Desks[1], world.Alice, Tuesday, 8, 17); // Alice, full day

        var fullDay = await AvailabilityAsync(world, world.Alice, new BookingSelection(Tuesday, BookingSlot.FullDay));

        Assert.Equal(DeskStatus.Booked, StatusOf(fullDay, "D01"));
        Assert.Equal(DeskStatus.Mine, StatusOf(fullDay, "D02"));
        Assert.Equal(DeskStatus.Unavailable, StatusOf(fullDay, "D03"));
        Assert.Equal(DeskStatus.Free, StatusOf(fullDay, "D04"));
        Assert.Equal(1, fullDay.FreeCount);
        Assert.Equal(new DateTime(2027, 3, 2, 8, 0, 0), fullDay.StartLocal);
        Assert.Equal(new DateTime(2027, 3, 2, 17, 0, 0), fullDay.EndLocal);
        Assert.NotNull(fullDay.OwnOverlappingBooking);
        Assert.Equal("D02", fullDay.OwnOverlappingBooking!.DeskCode);

        // Bob's morning booking does not block the afternoon; for Bob his desk is "mine", Alice's is just "booked".
        var afternoon = await AvailabilityAsync(world, world.Bob, new BookingSelection(Tuesday, BookingSlot.Afternoon));
        Assert.Equal(DeskStatus.Free, StatusOf(afternoon, "D01"));
        Assert.Equal(DeskStatus.Booked, StatusOf(afternoon, "D02"));
        Assert.Null(afternoon.OwnOverlappingBooking);

        var morning = await AvailabilityAsync(world, world.Bob, new BookingSelection(Tuesday, BookingSlot.Morning));
        Assert.Equal(DeskStatus.Mine, StatusOf(morning, "D01"));
    }

    [Fact]
    public async Task FloorAvailability_IgnoresCancelledBookings()
    {
        var world = await ArrangeAsync();
        var booking = await AddBookingAsync(world.Desks[0], world.Bob, Tuesday, 8, 17);
        await using (var _ = Arrange(out var db))
        {
            (await db.Bookings.SingleAsync(b => b.Id == booking)).Cancel(world.Bob.Id, Now);
            await db.SaveChangesAsync();
        }

        var result = await AvailabilityAsync(world, world.Alice, new BookingSelection(Tuesday, BookingSlot.FullDay));

        Assert.Equal(DeskStatus.Free, StatusOf(result, "D01"));
    }

    [Fact]
    public async Task FloorAvailability_LeavesOutInactiveAreasAndDesks_AndNullForInactiveFloor()
    {
        var world = await ArrangeAsync();
        await using (var _ = Arrange(out var db))
        {
            var closedArea = Area.Create(world.Area.FloorId, "Closed area");
            db.Areas.Add(closedArea);
            db.Desks.Add(Desk.Create(world.Site.Id, closedArea.Id, "X01"));
            closedArea.Deactivate(Now);
            (await db.Desks.SingleAsync(d => d.Id == world.Desks[3].Id)).Deactivate(Now);
            await db.SaveChangesAsync();
        }

        var result = await AvailabilityAsync(world, world.Alice, new BookingSelection(Tuesday));

        Assert.Single(result.Areas);
        Assert.DoesNotContain(result.Areas.SelectMany(a => a.Desks), d => d.Code is "X01" or "D04");

        await using (var _ = Arrange(out var db))
        {
            (await db.Floors.SingleAsync(f => f.Id == world.Area.FloorId)).Deactivate(Now);
            await db.SaveChangesAsync();
        }

        await using var alice = BookingActor.Act(factory, world.Alice, _clock);
        var queries = alice.Create<DeskAvailabilityQueries>();
        Assert.Null(await queries.GetFloorAvailabilityAsync(world.Area.FloorId, new BookingSelection(Tuesday)));
        Assert.Null((await queries.GetLocationsAsync()).FindFloor(world.Area.FloorId));
    }

    [Fact]
    public async Task Locations_ContainOnlySitesWithActiveDesks()
    {
        var world = await ArrangeAsync();
        Guid emptyFloorId;
        await using (var _ = Arrange(out var db))
        {
            var emptyFloor = Floor.Create((await db.Floors.SingleAsync(f => f.Id == world.Area.FloorId)).BuildingId, "Empty floor", 9);
            db.Floors.Add(emptyFloor);
            emptyFloorId = emptyFloor.Id;
            await db.SaveChangesAsync();
        }

        await using var alice = BookingActor.Act(factory, world.Alice, _clock);
        var locations = await alice.Create<DeskAvailabilityQueries>().GetLocationsAsync();

        var found = locations.FindFloor(world.Area.FloorId);
        Assert.NotNull(found);
        Assert.Equal(world.Site.Id, found.Value.Site.Id);
        Assert.Equal("Europe/Stockholm", found.Value.Site.TimeZoneId);
        Assert.Null(locations.FindFloor(emptyFloorId));
        Assert.DoesNotContain(locations.Sites, s => s.Name == "Site Alpha"); // seeded – closed to Alice (no grant, T17k)
    }

    [Fact]
    public async Task FloorAvailability_ReportsPolicyViolations_AndDefaultsDisallowedSlot()
    {
        var world = await ArrangeAsync(Open with { AllowedModes = BookingModes.HalfDay, MaxDaysAhead = 7, AllowWeekends = false });

        var tooFar = await AvailabilityAsync(world, world.Alice, new BookingSelection(new DateOnly(2027, 3, 16), BookingSlot.FullDay));

        Assert.Equal(BookingSlot.Morning, tooFar.Request.Slot); // full day not allowed → first allowed slot
        Assert.Equal([BookingSlot.Morning, BookingSlot.Afternoon], tooFar.Options.Slots);
        Assert.Contains(tooFar.Violations, v => v.Code == PolicyViolationCode.TooFarAhead);
        Assert.False(tooFar.CanBook);
        Assert.Equal(DeskStatus.Free, StatusOf(tooFar, "D04")); // status is still shown

        var saturday = await AvailabilityAsync(world, world.Alice, new BookingSelection(new DateOnly(2027, 3, 6), BookingSlot.Morning));
        Assert.Contains(saturday.Violations, v => v.Code == PolicyViolationCode.WeekendNotAllowed);

        var ok = await AvailabilityAsync(world, world.Alice, new BookingSelection(Tuesday, BookingSlot.Afternoon));
        Assert.True(ok.CanBook);
        Assert.Empty(ok.Violations);
    }

    [Fact]
    public async Task FloorAvailability_WithoutDate_PicksTodayOrNextBookableDay()
    {
        var world = await ArrangeAsync(Open with { AllowWeekends = false });

        var morning = await AvailabilityAsync(world, world.Alice, new BookingSelection());
        Assert.Equal(new DateOnly(2027, 3, 1), morning.Request.Date);
        Assert.Equal(BookingSlot.FullDay, morning.Request.Slot);

        // Friday after the workday → Monday.
        _clock.UtcNow = new DateTimeOffset(2027, 3, 5, 17, 0, 0, TimeSpan.Zero); // 18:00 CET
        var friday = await AvailabilityAsync(world, world.Alice, new BookingSelection());
        Assert.Equal(new DateOnly(2027, 3, 8), friday.Request.Date);
    }

    [Fact]
    public async Task DeskDays_ShowEachWeekdayOfTheWindow_WithFreeBookedMineAndOwnDeskElsewhere()
    {
        var world = await ArrangeAsync(Open with { AllowWeekends = false });
        await AddBookingAsync(world.Desks[0], world.Bob, Tuesday, 8, 12);                 // someone else, morning
        await AddBookingAsync(world.Desks[0], world.Alice, Tuesday.AddDays(1), 8, 17);    // Alice on this desk
        await AddBookingAsync(world.Desks[1], world.Alice, Tuesday.AddDays(2), 13, 17);   // Alice on another desk

        await using var actor = BookingActor.Act(factory, world.Alice, _clock);
        var result = await actor.Create<DeskAvailabilityQueries>()
            .GetDeskDaysAsync(world.Desks[0].Id, new BookingSelection(Tuesday, BookingSlot.FullDay));

        Assert.NotNull(result);
        Assert.Equal(Tuesday, result.Request.Date);
        Assert.Equal(23, result.Days.Count); // weekdays 1–31 March 2027
        Assert.DoesNotContain(result.Days, d => d.Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        DeskDay On(DateOnly date) => result.Days.Single(d => d.Date == date);
        Assert.Equal(DeskDayStatus.Booked, On(Tuesday).Status);
        Assert.Equal(DeskDayStatus.Mine, On(Tuesday.AddDays(1)).Status);
        Assert.Equal(DeskDayStatus.Free, On(Tuesday.AddDays(2)).Status);
        Assert.Equal("D02", On(Tuesday.AddDays(2)).OwnDeskCode);
        Assert.Equal(DeskDayStatus.Free, On(Tuesday.AddDays(3)).Status);
        Assert.Null(On(Tuesday.AddDays(3)).OwnDeskCode);

        // The afternoon is free on Tuesday (Bob has the morning only).
        var afternoon = await actor.Create<DeskAvailabilityQueries>()
            .GetDeskDaysAsync(world.Desks[0].Id, new BookingSelection(Tuesday, BookingSlot.Afternoon));
        Assert.Equal(DeskDayStatus.Free, afternoon!.Days.Single(d => d.Date == Tuesday).Status);
    }

    [Fact]
    public async Task DeskDays_AreCappedAtMaxPickerDays_ClosedOnPolicyLimits_AndNullForANotBookableDesk()
    {
        var world = await ArrangeAsync(Open with { MaxDaysAhead = 365 });

        await using var actor = BookingActor.Act(factory, world.Alice, _clock);
        var queries = actor.Create<DeskAvailabilityQueries>();
        var days = await queries.GetDeskDaysAsync(world.Desks[0].Id, new BookingSelection(Tuesday, BookingSlot.Custom, new TimeOnly(7, 0), new TimeOnly(9, 0)));

        Assert.NotNull(days);
        Assert.Equal(DeskAvailabilityQueries.MaxPickerDays, days.Days.Count);
        Assert.All(days.Days, d => Assert.Equal(DeskDayStatus.Closed, d.Status)); // 07:00 is before the workday
        Assert.All(days.Days, d => Assert.False(string.IsNullOrEmpty(d.Note)));
        Assert.Null(await queries.GetDeskDaysAsync(world.Desks[2].Id, new BookingSelection(Tuesday))); // D03 not bookable
        Assert.Null(await queries.GetDeskDaysAsync(Guid.NewGuid(), new BookingSelection(Tuesday)));
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Area Area, List<Desk> Desks, User Alice, User Bob);

    /// <summary>A fresh site (own policy) with four desks D01–D04 (D03 not bookable) and two users.</summary>
    private async Task<World> ArrangeAsync(BookingPolicySettings? policy = null)
    {
        await using var arrange = Arrange(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 4);
        desks[2].SetBookable(false);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, policy ?? Open));
        var world = new World(site, area, desks, TestData.AddUser(db), TestData.AddUser(db));
        await db.SaveChangesAsync();
        return world;
    }

    private async Task<FloorAvailability> AvailabilityAsync(World world, User user, BookingSelection selection)
    {
        await using var actor = BookingActor.Act(factory, user, _clock);
        var result = await actor.Create<DeskAvailabilityQueries>().GetFloorAvailabilityAsync(world.Area.FloorId, selection);
        Assert.NotNull(result);
        return result;
    }

    private static DeskStatus StatusOf(FloorAvailability availability, string code) =>
        availability.Areas.SelectMany(a => a.Desks).Single(d => d.Code == code).Status;

    /// <summary>Adds an active booking from <paramref name="fromHour"/> to <paramref name="toHour"/> Stockholm time (CET).</summary>
    private async Task<Guid> AddBookingAsync(Desk desk, User user, DateOnly date, int fromHour, int toHour)
    {
        await using var arrange = Arrange(out var db);
        var day = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var booking = Booking.Create(desk.Id, user.Id, day.AddHours(fromHour - 1), day.AddHours(toHour - 1), Now);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking.Id;
    }

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
