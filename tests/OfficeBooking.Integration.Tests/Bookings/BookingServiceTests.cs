using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Bookings;

/// <summary>
/// <see cref="IBookingService"/> against real PostgreSQL (T14): policy validation, overlap pre-check and the exclusion
/// constraint as the last line, ownership rules per role, audit, outbox and logging.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class BookingServiceTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 2027-03-01 08:00 in Stockholm (CET).</summary>
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 7, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Tuesday = new(2027, 3, 2);
    private static readonly DateOnly Wednesday = new(2027, 3, 3);
    private static readonly DateOnly Saturday = new(2027, 3, 6);

    /// <summary>Everything allowed – tests narrow what they need.</summary>
    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    private readonly FakeClock _clock = new(Now);

    // ---- create -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_OwnBooking_SavesBookingWithAuditAndOutbox()
    {
        var world = await ArrangeAsync();
        await using var alice = Act(world.Alice);

        var result = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));

        Assert.True(result.Succeeded, result.Message);
        var summary = result.Booking!;
        Assert.Equal(new DateTimeOffset(2027, 3, 2, 7, 0, 0, TimeSpan.Zero), summary.StartUtc); // 08:00 CET
        Assert.Equal(new DateTimeOffset(2027, 3, 2, 16, 0, 0, TimeSpan.Zero), summary.EndUtc);
        Assert.Equal(new DateTime(2027, 3, 2, 8, 0, 0), summary.StartLocal);
        Assert.Equal("Europe/Stockholm", summary.TimeZoneId);
        Assert.Equal(world.Site.Id, summary.SiteId);
        Assert.Equal("D01", summary.DeskCode);
        Assert.NotEmpty(summary.RowVersion);

        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var booking = await db.Bookings.SingleAsync(b => b.Id == summary.Id);
        Assert.Equal(BookingStatus.Active, booking.Status);
        Assert.Equal(world.Alice.Id, booking.UserId);
        Assert.Equal(world.Alice.DomainUsername, booking.CreatedBy);

        var audit = await db.AuditEntries.SingleAsync(a => a.EntityType == nameof(Booking) && a.EntityId == summary.Id.ToString());
        Assert.Equal(AuditActions.Created, audit.Action);
        Assert.Equal(world.Alice.DomainUsername, audit.Username);
        Assert.Equal(world.Site.Id, audit.SiteId);
        Assert.Equal(alice.CorrelationId, audit.CorrelationId);

        var payload = await SingleOutboxAsync(db, BookingEvents.Created, summary.Id);
        Assert.Equal(world.Site.Id, payload.SiteId);
        Assert.Equal(world.Alice.Id, payload.ActorUserId);
        Assert.Equal(summary.StartUtc, payload.StartUtc);
    }

    [Fact]
    public async Task Create_AfterDstChange_UsesSiteSummerTime()
    {
        var world = await ArrangeAsync();
        await using var alice = Act(world.Alice);

        // Stockholm switches to CEST (+2) on 2027-03-28.
        var result = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.Morning(new DateOnly(2027, 3, 29))));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(new DateTimeOffset(2027, 3, 29, 6, 0, 0, TimeSpan.Zero), result.Booking!.StartUtc);
        Assert.Equal(new DateTimeOffset(2027, 3, 29, 10, 0, 0, TimeSpan.Zero), result.Booking.EndUtc);
        Assert.Equal(new DateTime(2027, 3, 29, 12, 0, 0), result.Booking.EndLocal);
    }

    [Fact]
    public async Task Create_RejectedByPolicy_ReturnsAllViolationsAndSavesNothing()
    {
        var world = await ArrangeAsync(Open with { AllowWeekends = false, AllowedModes = BookingModes.FullDay });
        await using var alice = Act(world.Alice);

        var result = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.Morning(Saturday)));

        Assert.Equal(BookingOutcome.PolicyViolation, result.Outcome);
        Assert.Contains(result.Violations, v => v.Code == PolicyViolationCode.WeekendNotAllowed);
        Assert.Contains(result.Violations, v => v.Code == PolicyViolationCode.ModeNotAllowed);
        Assert.Equal(0, await CountBookingsAsync(world.Desk1.Id));
    }

    [Fact]
    public async Task Create_MaxActiveBookings_CountsOnlyUpcomingActiveBookingsOnTheSite()
    {
        var world = await ArrangeAsync(Open with { MaxActiveBookingsPerUser = 1 });
        await using var alice = Act(world.Alice);

        var first = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));
        var second = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Wednesday)));
        await alice.Service.CancelAsync(first.Booking!.Id);
        var third = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Wednesday)));

        Assert.True(first.Succeeded, first.Message);
        Assert.Equal(BookingOutcome.PolicyViolation, second.Outcome);
        Assert.Contains(second.Violations, v => v.Code == PolicyViolationCode.TooManyActiveBookings);
        Assert.True(third.Succeeded, third.Message); // the cancelled booking no longer counts
    }

    [Fact]
    public async Task Create_PolicyChange_AppliesToTheNextBooking()
    {
        var world = await ArrangeAsync(Open with { MaxDaysAhead = 0 });
        await using var alice = Act(world.Alice);

        var tooFar = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));
        await UpdatePolicyAsync(world.Site.Id, Open with { MaxDaysAhead = 7 });
        var allowed = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));

        Assert.Contains(tooFar.Violations, v => v.Code == PolicyViolationCode.TooFarAhead);
        Assert.True(allowed.Succeeded, allowed.Message);
    }

    [Fact]
    public async Task Create_DeskNotBookableOrInactiveLocation_IsUnavailable()
    {
        var world = await ArrangeAsync();
        await using (var arrange = Arrange(out var db))
        {
            var desk1 = await db.Desks.SingleAsync(d => d.Id == world.Desk1.Id);
            desk1.SetBookable(false);
            var area = await db.Areas.SingleAsync(a => a.Id == world.Desk2.AreaId);
            var otherArea = Area.Create(area.FloorId, "Closed area");
            otherArea.Deactivate(Now);
            db.Areas.Add(otherArea);
            db.Desks.Add(Desk.Create(world.Site.Id, otherArea.Id, "X01"));
            await db.SaveChangesAsync();
        }

        var closedDeskId = await QueryAsync(db => db.Desks.Where(d => d.SiteId == world.Site.Id && d.Code == "X01").Select(d => d.Id).SingleAsync());
        await using var alice = Act(world.Alice);

        var notBookable = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));
        var inactiveArea = await alice.Service.CreateAsync(new(closedDeskId, BookingRequest.FullDay(Tuesday)));
        var unknown = await alice.Service.CreateAsync(new(Guid.CreateVersion7(), BookingRequest.FullDay(Tuesday)));

        Assert.Equal(BookingOutcome.Unavailable, notBookable.Outcome);
        Assert.Equal(BookingOutcome.Unavailable, inactiveArea.Outcome);
        Assert.Equal(BookingOutcome.NotFound, unknown.Outcome);
    }

    [Fact]
    public async Task Create_DeskAlreadyBooked_IsConflictFromPreCheck()
    {
        var world = await ArrangeAsync();
        await using (var bob = Act(world.Bob))
        {
            Assert.True((await bob.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.Morning(Tuesday)))).Succeeded);
        }

        await using var alice = Act(world.Alice);
        var result = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));
        var afternoon = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.Afternoon(Tuesday)));

        Assert.Equal(BookingOutcome.Conflict, result.Outcome);
        Assert.Equal(BookingConflictKind.Desk, result.ConflictKind);
        Assert.Equal(BookingResult.DeskAlreadyBooked, result.Message);
        Assert.True(afternoon.Succeeded, afternoon.Message); // back-to-back is fine
    }

    [Fact]
    public async Task Create_UserAlreadyHasOverlappingBooking_IsUserConflict()
    {
        var world = await ArrangeAsync();
        await using var alice = Act(world.Alice);

        await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));
        var result = await alice.Service.CreateAsync(new(world.Desk2.Id, BookingRequest.Custom(Tuesday, new(9, 0), new(10, 0))));

        Assert.Equal(BookingOutcome.Conflict, result.Outcome);
        Assert.Equal(BookingConflictKind.User, result.ConflictKind);
        Assert.StartsWith("You already", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_ConcurrentRequestsForSameDesk_ExactlyOneWins()
    {
        const int contenders = 8;
        var world = await ArrangeAsync();
        var users = new List<User>();
        await using (var arrange = Arrange(out var db))
        {
            users.AddRange(Enumerable.Range(0, contenders).Select(_ => TestData.AddUser(db)));
            await db.SaveChangesAsync();
        }

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = users.Select(user => Task.Run(async () =>
        {
            await using var actor = Act(user);
            await start.Task;
            return await actor.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));
        })).ToList();
        start.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.Single(results, r => r.Succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Equal(BookingConflictKind.Desk, r.ConflictKind));
        Assert.Equal(1, await CountBookingsAsync(world.Desk1.Id));
    }

    [Fact]
    public async Task Create_ConcurrentRequestsOfOneUserForDifferentDesks_ExactlyOneWins()
    {
        const int contenders = 6;
        var world = await ArrangeAsync();
        var desks = new List<Desk>();
        await using (var arrange = Arrange(out var db))
        {
            desks.AddRange(Enumerable.Range(1, contenders).Select(n => Desk.Create(world.Site.Id, world.Desk1.AreaId, $"R{n:00}")));
            db.Desks.AddRange(desks);
            await db.SaveChangesAsync();
        }

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = desks.Select(desk => Task.Run(async () =>
        {
            await using var actor = Act(world.Alice);
            await start.Task;
            return await actor.Service.CreateAsync(new(desk.Id, BookingRequest.FullDay(Tuesday)));
        })).ToList();
        start.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.Single(results, r => r.Succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Equal(BookingConflictKind.User, r.ConflictKind));
        Assert.Equal(1, await QueryAsync(db => db.Bookings.CountAsync(b => b.UserId == world.Alice.Id && b.Status == BookingStatus.Active)));
    }

    [Fact]
    public async Task Create_RaceLostAtDatabase_ExclusionConstraintBecomesConflict()
    {
        var world = await ArrangeAsync();

        // Bob's booking is inserted but not committed: Alice's pre-check cannot see it, her INSERT waits for Bob's
        // transaction and fails with 23P01 once it commits.
        var (bobScope, bobDb) = factory.CreateDbContext();
        await using var _ = bobScope;
        await using var bobTransaction = await bobDb.Database.BeginTransactionAsync();
        bobDb.Bookings.Add(Booking.Create(
            world.Desk1.Id, world.Bob.Id, new DateTimeOffset(2027, 3, 2, 7, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 3, 2, 16, 0, 0, TimeSpan.Zero), Now));
        await bobDb.SaveChangesAsync();

        var aliceTask = Task.Run(async () =>
        {
            await using var alice = Act(world.Alice);
            return (await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday))), alice.CorrelationId);
        });
        await WaitUntilBlockedOnLockAsync(aliceTask);
        await bobTransaction.CommitAsync();
        var (result, correlationId) = await aliceTask;

        Assert.Equal(BookingOutcome.Conflict, result.Outcome);
        Assert.Equal(BookingConflictKind.Desk, result.ConflictKind);
        Assert.Equal(1, await CountBookingsAsync(world.Desk1.Id));
        Assert.Equal(0, await QueryAsync(db => db.AuditEntries.CountAsync(a => a.CorrelationId == correlationId)));

        var log = await WaitForLogAsync(correlationId, "Warning");
        Assert.Equal("Booking", log.Module);
        Assert.Equal("CreateBooking", log.Action);
        Assert.Equal(world.Site.Id, log.SiteId);
        Assert.Equal(world.Alice.DomainUsername, log.Username);
        Assert.Contains("database", log.Message, StringComparison.Ordinal);
    }

    // ---- create for someone else ----------------------------------------------------------------------------------

    [Fact]
    public async Task CreateForOtherUser_RegularUser_IsForbidden()
    {
        var world = await ArrangeAsync();
        await using var alice = Act(world.Alice);

        var result = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday), world.Bob.Id));

        Assert.Equal(BookingOutcome.Forbidden, result.Outcome);
        Assert.Equal(0, await CountBookingsAsync(world.Desk1.Id));
    }

    [Fact]
    public async Task CreateForOtherUser_SiteManagerOfTheSite_IsAllowed()
    {
        var world = await ArrangeAsync();
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        var result = await manager.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday), world.Bob.Id));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(world.Bob.Id, result.Booking!.UserId);
        var payload = await QueryAsync(db => SingleOutboxAsync(db, BookingEvents.Created, result.Booking.Id));
        Assert.Equal(world.Manager.Id, payload.ActorUserId);
        Assert.Equal(world.Bob.Id, payload.UserId);
    }

    [Fact]
    public async Task CreateForOtherUser_ManagerOfAnotherSite_IsForbidden()
    {
        var world = await ArrangeAsync();
        await using var manager = Act(world.Manager, BookingActor.AdminOf(Guid.CreateVersion7()));

        var result = await manager.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday), world.Bob.Id));

        Assert.Equal(BookingOutcome.Forbidden, result.Outcome);
    }

    [Fact]
    public async Task CreateForOtherUser_DeactivatedOrUnknownUser_IsRejected()
    {
        var world = await ArrangeAsync();
        await using (var arrange = Arrange(out var db))
        {
            (await db.Users.SingleAsync(u => u.Id == world.Bob.Id)).Deactivate(Now);
            await db.SaveChangesAsync();
        }

        await using var admin = Act(world.Manager, BookingActor.GlobalAdmin());
        var deactivated = await admin.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday), world.Bob.Id));
        var unknown = await admin.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday), Guid.CreateVersion7()));

        Assert.Equal(BookingOutcome.Unavailable, deactivated.Outcome);
        Assert.Equal(BookingOutcome.NotFound, unknown.Outcome);
    }

    // ---- cancel ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Cancel_OwnBooking_CancelsWithAuditAndOutbox()
    {
        var world = await ArrangeAsync();
        await using var alice = Act(world.Alice);
        var booking = (await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)))).Booking!;

        var result = await alice.Service.CancelAsync(booking.Id, booking.RowVersion);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(BookingStatus.Cancelled, result.Booking!.Status);
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var saved = await db.Bookings.SingleAsync(b => b.Id == booking.Id);
        Assert.Equal(BookingStatus.Cancelled, saved.Status);
        Assert.Equal(world.Alice.Id, saved.CancelledByUserId);
        Assert.Equal(Now, saved.CancelledAt);
        Assert.True(await db.AuditEntries.AnyAsync(a => a.EntityId == booking.Id.ToString() && a.Action == AuditActions.BookingCancelled));
        Assert.Equal("Cancelled", (await SingleOutboxAsync(db, BookingEvents.Cancelled, booking.Id)).Status);
    }

    [Fact]
    public async Task Cancel_SomeoneElsesBooking_RegularUser_IsForbidden()
    {
        var world = await ArrangeAsync();
        var booking = await BookAsync(world.Bob, world.Desk1.Id, Tuesday);
        await using var alice = Act(world.Alice);

        var result = await alice.Service.CancelAsync(booking.Id);

        Assert.Equal(BookingOutcome.Forbidden, result.Outcome);
        Assert.Equal(BookingStatus.Active, await StatusAsync(booking.Id));
    }

    [Fact]
    public async Task Cancel_SomeoneElsesBooking_SiteManager_IsAllowedEvenAfterCutoff()
    {
        var world = await ArrangeAsync(Open with { CancellationCutoff = TimeSpan.FromDays(7) });
        var booking = await BookAsync(world.Bob, world.Desk1.Id, Tuesday);
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        var result = await manager.Service.CancelAsync(booking.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(BookingStatus.Cancelled, await StatusAsync(booking.Id));
        Assert.Equal(world.Manager.Id, await QueryAsync(db => db.Bookings.Where(b => b.Id == booking.Id).Select(b => b.CancelledByUserId).SingleAsync()));
    }

    [Fact]
    public async Task Cancel_SomeoneElsesBooking_ManagerOfAnotherSite_IsForbidden()
    {
        var world = await ArrangeAsync();
        var booking = await BookAsync(world.Bob, world.Desk1.Id, Tuesday);
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(Guid.CreateVersion7()));

        var result = await manager.Service.CancelAsync(booking.Id);

        Assert.Equal(BookingOutcome.Forbidden, result.Outcome);
        Assert.Equal(BookingStatus.Active, await StatusAsync(booking.Id));
    }

    [Fact]
    public async Task Cancel_OwnBookingAfterCutoff_IsPolicyViolation()
    {
        var world = await ArrangeAsync(Open with { CancellationCutoff = TimeSpan.FromDays(2) });
        var booking = await BookAsync(world.Alice, world.Desk1.Id, Tuesday); // starts in 24 h
        await using var alice = Act(world.Alice);

        var result = await alice.Service.CancelAsync(booking.Id);

        Assert.Equal(BookingOutcome.PolicyViolation, result.Outcome);
        Assert.Contains(result.Violations, v => v.Code == PolicyViolationCode.CancellationCutoffPassed);
        Assert.Equal(BookingStatus.Active, await StatusAsync(booking.Id));
    }

    [Fact]
    public async Task Cancel_TwiceOrAfterEnd_IsInvalidState()
    {
        var world = await ArrangeAsync();
        var booking = await BookAsync(world.Alice, world.Desk1.Id, Tuesday);
        var other = await BookAsync(world.Alice, world.Desk1.Id, Wednesday);
        await using var alice = Act(world.Alice);

        Assert.True((await alice.Service.CancelAsync(booking.Id)).Succeeded);
        var again = await alice.Service.CancelAsync(booking.Id);
        _clock.UtcNow = new DateTimeOffset(2027, 3, 3, 18, 0, 0, TimeSpan.Zero);
        var ended = await alice.Service.CancelAsync(other.Id);

        Assert.Equal(BookingOutcome.InvalidState, again.Outcome);
        Assert.Equal(BookingOutcome.InvalidState, ended.Outcome);
        Assert.Contains("ended", ended.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancel_WithStaleRowVersion_IsConcurrencyConflict()
    {
        var world = await ArrangeAsync();
        var booking = await BookAsync(world.Alice, world.Desk1.Id, Tuesday);
        await using (var alice = Act(world.Alice))
        {
            Assert.True((await alice.Service.RescheduleAsync(booking.Id, new(world.Desk2.Id, BookingRequest.FullDay(Tuesday)))).Succeeded);
        }

        await using var again = Act(world.Alice);
        var result = await again.Service.CancelAsync(booking.Id, booking.RowVersion);

        Assert.Equal(BookingOutcome.Concurrency, result.Outcome);
        Assert.Equal(BookingStatus.Active, await StatusAsync(booking.Id));
    }

    [Fact]
    public async Task Cancel_UnknownBooking_IsNotFound()
    {
        var world = await ArrangeAsync();
        await using var alice = Act(world.Alice);

        Assert.Equal(BookingOutcome.NotFound, (await alice.Service.CancelAsync(Guid.CreateVersion7())).Outcome);
    }

    // ---- reschedule -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Reschedule_OwnBooking_MovesDeskAndTimeWithAuditAndOutbox()
    {
        var world = await ArrangeAsync();
        var booking = await BookAsync(world.Alice, world.Desk1.Id, Tuesday);
        await using var alice = Act(world.Alice);

        // Overlaps the booking's own current slot – must not count as a conflict with itself.
        var result = await alice.Service.RescheduleAsync(
            booking.Id, new(world.Desk2.Id, BookingRequest.Custom(Tuesday, new(10, 0), new(15, 30)), booking.RowVersion));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(booking.Id, result.Booking!.Id);
        Assert.Equal(world.Desk2.Id, result.Booking.DeskId);
        Assert.Equal(new DateTime(2027, 3, 2, 15, 30, 0), result.Booking.EndLocal);
        Assert.NotEqual(booking.RowVersion, result.Booking.RowVersion);

        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        Assert.True(await db.AuditEntries.AnyAsync(a => a.EntityId == booking.Id.ToString() && a.Action == AuditActions.BookingRescheduled));
        Assert.Equal(world.Desk2.Id, (await SingleOutboxAsync(db, BookingEvents.Rescheduled, booking.Id)).DeskId);
    }

    [Fact]
    public async Task Reschedule_OntoBookedDesk_IsConflict()
    {
        var world = await ArrangeAsync();
        var mine = await BookAsync(world.Alice, world.Desk1.Id, Tuesday);
        await BookAsync(world.Bob, world.Desk2.Id, Tuesday);
        await using var alice = Act(world.Alice);

        var result = await alice.Service.RescheduleAsync(mine.Id, new(world.Desk2.Id, BookingRequest.FullDay(Tuesday)));

        Assert.Equal(BookingConflictKind.Desk, result.ConflictKind);
        Assert.Equal(world.Desk1.Id, await QueryAsync(db => db.Bookings.Where(b => b.Id == mine.Id).Select(b => b.DeskId).SingleAsync()));
    }

    [Fact]
    public async Task Reschedule_SomeoneElsesBooking_RegularUserForbidden_SiteAdminAllowed()
    {
        var world = await ArrangeAsync();
        var booking = await BookAsync(world.Bob, world.Desk1.Id, Tuesday);

        BookingResult denied;
        await using (var alice = Act(world.Alice))
        {
            denied = await alice.Service.RescheduleAsync(booking.Id, new(world.Desk1.Id, BookingRequest.FullDay(Wednesday)));
        }

        await using var admin = Act(world.Manager, BookingActor.AdminOf(world.Site.Id));
        var allowed = await admin.Service.RescheduleAsync(booking.Id, new(world.Desk1.Id, BookingRequest.FullDay(Wednesday)));

        Assert.Equal(BookingOutcome.Forbidden, denied.Outcome);
        Assert.True(allowed.Succeeded, allowed.Message);
        Assert.Equal(new DateOnly(2027, 3, 3), DateOnly.FromDateTime(allowed.Booking!.StartLocal));
    }

    [Fact]
    public async Task Reschedule_OwnBookingAfterCutoff_IsPolicyViolation()
    {
        var world = await ArrangeAsync(Open with { CancellationCutoff = TimeSpan.FromDays(2) });
        var booking = await BookAsync(world.Alice, world.Desk1.Id, Tuesday);
        await using var alice = Act(world.Alice);

        var result = await alice.Service.RescheduleAsync(booking.Id, new(world.Desk1.Id, BookingRequest.FullDay(new DateOnly(2027, 3, 10))));

        Assert.Contains(result.Violations, v => v.Code == PolicyViolationCode.CancellationCutoffPassed);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Desk Desk1, Desk Desk2, User Alice, User Bob, User Manager);

    /// <summary>A fresh site (own policy override) with two desks and three users.</summary>
    private async Task<World> ArrangeAsync(BookingPolicySettings? policy = null)
    {
        await using var arrange = Arrange(out var db);
        var (site, _, desks) = TestData.AddSiteWithDesks(db, 2);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, policy ?? Open));
        var world = new World(site, desks[0], desks[1], TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db));
        await db.SaveChangesAsync();
        return world;
    }

    private BookingActor Act(User user, params System.Security.Claims.Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out Infrastructure.Persistence.AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }

    private async Task<BookingSummary> BookAsync(User user, Guid deskId, DateOnly date)
    {
        await using var actor = Act(user);
        var result = await actor.Service.CreateAsync(new(deskId, BookingRequest.FullDay(date)));
        Assert.True(result.Succeeded, result.Message);
        return result.Booking!;
    }

    private async Task UpdatePolicyAsync(Guid siteId, BookingPolicySettings settings)
    {
        await using var arrange = Arrange(out var db);
        (await db.BookingPolicies.SingleAsync(p => p.SiteId == siteId)).Update(settings);
        await db.SaveChangesAsync();
    }

    private async Task<T> QueryAsync<T>(Func<Infrastructure.Persistence.AppDbContext, Task<T>> query)
    {
        await using var arrange = Arrange(out var db);
        return await query(db);
    }

    private Task<int> CountBookingsAsync(Guid deskId) =>
        QueryAsync(db => db.Bookings.CountAsync(b => b.DeskId == deskId && b.Status == BookingStatus.Active));

    private Task<BookingStatus> StatusAsync(Guid bookingId) =>
        QueryAsync(db => db.Bookings.Where(b => b.Id == bookingId).Select(b => b.Status).SingleAsync());

    private static async Task<BookingEventPayload> SingleOutboxAsync(Infrastructure.Persistence.AppDbContext db, string type, Guid bookingId)
    {
        var payloads = (await db.OutboxMessages.AsNoTracking().Where(m => m.Type == type).Select(m => m.Payload).ToListAsync())
            .Select(BookingEvents.Read)
            .Where(p => p!.BookingId == bookingId)
            .ToList();
        return Assert.Single(payloads)!;
    }

    /// <summary>Waits until some session of the test database waits for a lock (the blocked INSERT).</summary>
    private async Task WaitUntilBlockedOnLockAsync(Task pending)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && !pending.IsCompleted)
        {
            var waiting = await QueryAsync(db => db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()")
                .SingleAsync());
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("The booking insert did not wait for the other transaction (or finished early).");
    }

    private async Task<Domain.Logging.SystemLog> WaitForLogAsync(string correlationId, string level)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            var log = await QueryAsync(db => db.SystemLogs.AsNoTracking()
                .Where(l => l.CorrelationId == correlationId && l.Level == level)
                .OrderBy(l => l.Id)
                .FirstOrDefaultAsync());
            if (log is not null)
            {
                return log;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Expected log entry was not written in time.");
            }

            await Task.Delay(100);
        }
    }
}
