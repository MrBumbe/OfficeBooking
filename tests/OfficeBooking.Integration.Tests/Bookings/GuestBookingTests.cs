using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Bookings;

/// <summary>
/// Booking for external guests and on behalf of others (T17m, ADR-048): who may do it, several guest desks at the same
/// time, quota/policy rules, the changed database constraint and how guest bookings are shown.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class GuestBookingTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 2027-03-01 08:00 in Stockholm (CET).</summary>
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 7, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Tuesday = new(2027, 3, 2);
    private static readonly DateOnly Wednesday = new(2027, 3, 3);
    private static readonly DateOnly Saturday = new(2027, 3, 6);

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    private static readonly GuestInput Jane = new("Jane Doe", "Example Corp");

    private readonly FakeClock _clock = new(Now);

    // ---- who may book for guests --------------------------------------------------------------------------------

    [Fact]
    public async Task Guest_RegularUser_IsForbidden()
    {
        var world = await ArrangeAsync();
        await using var alice = Act(world.Alice);

        var result = await alice.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), Guest: Jane));

        Assert.Equal(BookingOutcome.Forbidden, result.Outcome);
        Assert.Equal(0, await CountActiveAsync(world.Desks[0].Id));
    }

    [Theory]
    [InlineData("manager")]
    [InlineData("admin")]
    [InlineData("global")]
    public async Task Guest_ManagersOfTheSite_AreAllowed(string role)
    {
        var world = await ArrangeAsync();
        var claims = role switch
        {
            "manager" => BookingActor.ManagerOf(world.Site.Id),
            "admin" => BookingActor.AdminOf(world.Site.Id),
            _ => BookingActor.GlobalAdmin(),
        };
        await using var manager = Act(world.Manager, claims);

        var result = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), Guest: Jane));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(world.Manager.Id, result.Booking!.UserId); // the person booking is the host
        Assert.Equal("Jane Doe", result.Booking.GuestName);
        var booking = await QueryAsync(db => db.Bookings.AsNoTracking().SingleAsync(b => b.Id == result.Booking.Id));
        Assert.Equal("Example Corp", booking.GuestCompany);
        Assert.True(booking.IsGuest);
    }

    [Fact]
    public async Task Guest_ManagerOfAnotherSite_IsForbidden()
    {
        var world = await ArrangeAsync();
        await using var manager = Act(world.Manager, BookingActor.AdminOf(Guid.CreateVersion7()));

        var result = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), Guest: Jane));

        Assert.Equal(BookingOutcome.Forbidden, result.Outcome);
    }

    [Fact]
    public async Task Guest_WithAnotherHost_BelongsToTheHost()
    {
        var world = await ArrangeAsync();
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        var result = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), world.Bob.Id, Jane));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(world.Bob.Id, result.Booking!.UserId);
        var payload = await QueryAsync(db => SingleOutboxAsync(db, result.Booking.Id));
        Assert.True(payload.IsGuest);
        Assert.Equal(world.Manager.Id, payload.ActorUserId);
        var json = await QueryAsync(db => db.OutboxMessages.AsNoTracking()
            .Where(m => m.Type == BookingEvents.Created).Select(m => m.Payload).ToListAsync());
        Assert.DoesNotContain(json, p => p.Contains("Jane Doe", StringComparison.Ordinal)); // no personal data in the outbox
    }

    [Fact]
    public async Task Guest_BlankName_IsRejected()
    {
        var world = await ArrangeAsync();
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        var result = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), Guest: new GuestInput("  ")));

        Assert.Equal(BookingOutcome.InvalidState, result.Outcome);
        Assert.Equal(0, await CountActiveAsync(world.Desks[0].Id));
    }

    // ---- several desks at once --------------------------------------------------------------------------------------

    [Fact]
    public async Task Guest_SeveralGuestDesksAtTheSameTime_AndTheHostsOwnDesk_AreAllowed()
    {
        var world = await ArrangeAsync();
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        var own = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday)));
        var guest1 = await manager.Service.CreateAsync(new(world.Desks[1].Id, BookingRequest.FullDay(Tuesday), Guest: Jane));
        var guest2 = await manager.Service.CreateAsync(new(world.Desks[2].Id, BookingRequest.Morning(Tuesday), Guest: new GuestInput("John Doe")));

        Assert.True(own.Succeeded, own.Message);
        Assert.True(guest1.Succeeded, guest1.Message);
        Assert.True(guest2.Succeeded, guest2.Message);
        Assert.Equal(3, await QueryAsync(db => db.Bookings.CountAsync(b => b.UserId == world.Manager.Id && b.Status == BookingStatus.Active)));
    }

    [Fact]
    public async Task Guest_DeskAlreadyBooked_IsDeskConflict()
    {
        var world = await ArrangeAsync();
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), Guest: Jane));
        var second = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.Morning(Tuesday), Guest: new GuestInput("John Doe")));

        Assert.Equal(BookingOutcome.Conflict, second.Outcome);
        Assert.Equal(BookingConflictKind.Desk, second.ConflictKind);
    }

    [Fact]
    public async Task Colleague_TwiceAtTheSameTime_IsUserConflict()
    {
        var world = await ArrangeAsync();
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        var first = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), world.Bob.Id));
        var second = await manager.Service.CreateAsync(new(world.Desks[1].Id, BookingRequest.Morning(Tuesday), world.Bob.Id));

        Assert.True(first.Succeeded, first.Message);
        Assert.Equal(BookingOutcome.Conflict, second.Outcome);
        Assert.Equal(BookingConflictKind.User, second.ConflictKind);
        Assert.StartsWith("The user already", second.Message, StringComparison.Ordinal);
    }

    // ---- policy and quota ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Guest_DoesNotCountTowardsTheHostsQuota_AndIsNotLimitedByIt()
    {
        var world = await ArrangeAsync(Open with { MaxActiveBookingsPerUser = 1 });
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        var guest1 = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), Guest: Jane));
        var own = await manager.Service.CreateAsync(new(world.Desks[1].Id, BookingRequest.FullDay(Wednesday)));
        var guest2 = await manager.Service.CreateAsync(new(world.Desks[2].Id, BookingRequest.FullDay(Wednesday), Guest: Jane));
        var ownAgain = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Wednesday)));

        Assert.True(guest1.Succeeded, guest1.Message);
        Assert.True(own.Succeeded, own.Message); // the guest booking did not use up the quota
        Assert.True(guest2.Succeeded, guest2.Message); // the full quota does not stop guest bookings
        Assert.Equal(BookingOutcome.PolicyViolation, ownAgain.Outcome);
        Assert.Contains(ownAgain.Violations, v => v.Code == PolicyViolationCode.TooManyActiveBookings);
    }

    [Fact]
    public async Task Colleague_CountsTowardsTheColleaguesQuota()
    {
        var world = await ArrangeAsync(Open with { MaxActiveBookingsPerUser = 1 });
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        var first = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), world.Bob.Id));
        var second = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Wednesday), world.Bob.Id));

        Assert.True(first.Succeeded, first.Message);
        Assert.Equal(BookingOutcome.PolicyViolation, second.Outcome);
        Assert.Contains(second.Violations, v => v.Code == PolicyViolationCode.TooManyActiveBookings);
    }

    [Fact]
    public async Task Guest_PolicyStillApplies()
    {
        var world = await ArrangeAsync(Open with { AllowWeekends = false });
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        var result = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Saturday), Guest: Jane));

        Assert.Equal(BookingOutcome.PolicyViolation, result.Outcome);
        Assert.Contains(result.Violations, v => v.Code == PolicyViolationCode.WeekendNotAllowed);
    }

    // ---- reschedule / cancel -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Guest_HostMovesItOntoATimeOfHisOwnBooking_AndCancelsIt()
    {
        var world = await ArrangeAsync();
        await using (var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            Assert.True((await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), world.Bob.Id, Jane))).Succeeded);
        }

        await using var bob = Act(world.Bob);
        var own = await bob.Service.CreateAsync(new(world.Desks[1].Id, BookingRequest.FullDay(Wednesday)));
        var guestId = await QueryAsync(db => db.Bookings.Where(b => b.GuestName != null && b.UserId == world.Bob.Id).Select(b => b.Id).SingleAsync());

        var moved = await bob.Service.RescheduleAsync(guestId, new(world.Desks[2].Id, BookingRequest.FullDay(Wednesday)));
        var cancelled = await bob.Service.CancelAsync(guestId);

        Assert.True(own.Succeeded, own.Message);
        Assert.True(moved.Succeeded, moved.Message);
        Assert.Equal("Jane Doe", moved.Booking!.GuestName);
        Assert.True(cancelled.Succeeded, cancelled.Message);
    }

    [Fact]
    public async Task Guest_SomeoneElse_CannotCancelIt()
    {
        var world = await ArrangeAsync();
        BookingResult guest;
        await using (var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            guest = await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), Guest: Jane));
        }

        await using var alice = Act(world.Alice);

        var result = await alice.Service.CancelAsync(guest.Booking!.Id);

        Assert.Equal(BookingOutcome.Forbidden, result.Outcome);
    }

    // ---- database guarantee ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Database_AllowsOverlappingGuestBookingsOfOneHost_ButNotOverlappingOwnBookings()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (_, _, desks) = TestData.AddSiteWithDesks(db, 4);
        var host = TestData.AddUser(db);
        db.Bookings.Add(Booking.Create(desks[0].Id, host.Id, TestData.At(8), TestData.At(17), TestData.Now));
        db.Bookings.Add(Booking.CreateForGuest(desks[1].Id, host.Id, "Jane Doe", null, TestData.At(8), TestData.At(17), TestData.Now));
        db.Bookings.Add(Booking.CreateForGuest(desks[2].Id, host.Id, "John Doe", null, TestData.At(9), TestData.At(12), TestData.Now));
        await db.SaveChangesAsync();

        db.Bookings.Add(Booking.Create(desks[3].Id, host.Id, TestData.At(10), TestData.At(11), TestData.Now));
        var ex = await Assert.ThrowsAsync<BookingConflictException>(() => db.SaveChangesAsync());
        Assert.Equal(BookingConflictKind.User, ex.Kind);
    }

    [Fact]
    public async Task Database_GuestBookingOnABookedDesk_IsDeskConflict()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (_, _, desks) = TestData.AddSiteWithDesks(db, 1);
        var host = TestData.AddUser(db);
        db.Bookings.Add(Booking.CreateForGuest(desks[0].Id, host.Id, "Jane Doe", null, TestData.At(8), TestData.At(17), TestData.Now));
        await db.SaveChangesAsync();

        db.Bookings.Add(Booking.CreateForGuest(desks[0].Id, host.Id, "John Doe", null, TestData.At(9), TestData.At(10), TestData.Now));
        var ex = await Assert.ThrowsAsync<BookingConflictException>(() => db.SaveChangesAsync());
        Assert.Equal(BookingConflictKind.Desk, ex.Kind);
    }

    // ---- display ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Availability_ShowsGuestName_ToEveryone_AndTheHost_OnlyToManagers()
    {
        var world = await ArrangeAsync();
        await using (var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            Assert.True((await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), Guest: Jane))).Succeeded);
        }

        var selection = new BookingSelection(Tuesday, BookingSlot.FullDay, null, null);
        FloorAvailability? asUser, asManager;
        await using (var alice = Act(world.Alice))
        {
            asUser = await alice.Create<DeskAvailabilityQueries>().GetFloorAvailabilityAsync(world.FloorId, selection);
        }

        await using (var managerAgain = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            asManager = await managerAgain.Create<DeskAvailabilityQueries>().GetFloorAvailabilityAsync(world.FloorId, selection);
        }

        var userDesk = asUser!.Areas.SelectMany(a => a.Desks).Single(d => d.Id == world.Desks[0].Id);
        Assert.Equal(DeskStatus.Booked, userDesk.Status);
        Assert.Equal("Guest: Jane Doe (Example Corp)", userDesk.BookedBy);
        Assert.False(asUser.CanManage);

        var managerDesk = asManager!.Areas.SelectMany(a => a.Desks).Single(d => d.Id == world.Desks[0].Id);
        Assert.Equal(DeskStatus.Booked, managerDesk.Status); // a guest desk is not "yours"
        Assert.Equal($"Guest: Jane Doe (Example Corp) – host {world.Manager.DisplayName}", managerDesk.BookedBy);
        Assert.Null(asManager.OwnOverlappingBooking); // the guest booking is not the host's own desk
        Assert.True(asManager.CanManage);
        Assert.True(asManager.CanBookForOthers);
    }

    [Fact]
    public async Task Availability_ManagerWithFullQuota_CanStillBookForOthers()
    {
        var world = await ArrangeAsync(Open with { MaxActiveBookingsPerUser = 1 });
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));
        Assert.True((await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday)))).Succeeded);

        var availability = await manager.Create<DeskAvailabilityQueries>().GetFloorAvailabilityAsync(world.FloorId, new BookingSelection(Wednesday, BookingSlot.FullDay, null, null));

        Assert.False(availability!.CanBook);
        Assert.True(availability.CanBookForOthers);
        Assert.True(availability.CanBookAny);
    }

    [Fact]
    public async Task MyBookings_HostSeesTheGuestBooking()
    {
        var world = await ArrangeAsync();
        await using (var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), world.Bob.Id, Jane));
        }

        await using var bob = Act(world.Bob);

        var list = await bob.Create<MyBookingsQueries>().GetAsync(MyBookingsTab.Upcoming);

        var item = Assert.Single(list.Items);
        Assert.Equal("Jane Doe", item.GuestName);
        Assert.Equal("Example Corp", item.GuestCompany);
    }

    // ---- person lookup -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Lookup_ManagerFindsAndResolvesUsers_RegularUserGetsNothing()
    {
        var world = await ArrangeAsync();
        var term = world.Bob.DisplayName[^6..].ToLowerInvariant(); // unique part (many test users share the prefix)

        IReadOnlyList<BookingUserOption> found;
        BookingUserOption? byText, byUsername;
        await using (var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            var lookup = manager.Resolve<IBookingUserLookup>();
            found = await lookup.SearchAsync(world.Site.Id, term);
            byText = await lookup.ResolveAsync(world.Desks[0].Id, $"{world.Bob.DisplayName} ({world.Bob.DomainUsername})");
            byUsername = await lookup.ResolveAsync(world.Desks[0].Id, world.Bob.DomainUsername.ToLowerInvariant());
        }

        IReadOnlyList<BookingUserOption> aliceFound;
        BookingUserOption? aliceResolved;
        await using (var alice = Act(world.Alice))
        {
            var lookup = alice.Resolve<IBookingUserLookup>();
            aliceFound = await lookup.SearchAsync(world.Site.Id, term);
            aliceResolved = await lookup.ResolveAsync(world.Desks[0].Id, world.Bob.DomainUsername);
        }

        Assert.Contains(found, u => u.Id == world.Bob.Id);
        Assert.Equal(world.Bob.Id, byText?.Id);
        Assert.Equal(world.Bob.Id, byUsername?.Id);
        Assert.Empty(aliceFound);
        Assert.Null(aliceResolved);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Guid FloorId, List<Desk> Desks, User Alice, User Bob, User Manager);

    private async Task<World> ArrangeAsync(BookingPolicySettings? policy = null)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 3);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, policy ?? Open));
        var world = new World(site, area.FloorId, desks, TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db));
        await db.SaveChangesAsync();
        return world;
    }

    private BookingActor Act(User user, params System.Security.Claims.Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);

    private async Task<T> QueryAsync<T>(Func<Infrastructure.Persistence.AppDbContext, Task<T>> query)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await query(db);
    }

    private Task<int> CountActiveAsync(Guid deskId) =>
        QueryAsync(db => db.Bookings.CountAsync(b => b.DeskId == deskId && b.Status == BookingStatus.Active));

    private static async Task<BookingEventPayload> SingleOutboxAsync(Infrastructure.Persistence.AppDbContext db, Guid bookingId)
    {
        var payloads = (await db.OutboxMessages.AsNoTracking().Where(m => m.Type == BookingEvents.Created).Select(m => m.Payload).ToListAsync())
            .Select(BookingEvents.Read)
            .Where(p => p!.BookingId == bookingId)
            .ToList();
        return Assert.Single(payloads)!;
    }
}
