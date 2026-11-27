using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Bookings;

/// <summary>
/// Site access for booking (T17k, ADR-046): sites are closed by default and hidden from users without a grant; user and
/// group grants, until further notice or through a last day; the booking service enforces it; administrators manage
/// grants and choose whether bookings that lose their access are cancelled.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class SiteAccessTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 2027-03-01 08:00 in Stockholm (CET).</summary>
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 7, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Tuesday = new(2027, 3, 2);
    private static readonly DateOnly Wednesday = new(2027, 3, 3);
    private static readonly DateOnly Thursday = new(2027, 3, 4);

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    private readonly FakeClock _clock = new(Now);

    // ---- closed by default, hidden, enforced ---------------------------------------------------------------------

    [Fact]
    public async Task SiteWithoutGrants_IsHiddenAndClosedForUsers_ButOpenToItsManager()
    {
        var world = await ArrangeAsync();
        await using var alice = Act(world.Alice);
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));

        var aliceLocations = await alice.Create<DeskAvailabilityQueries>().GetLocationsAsync();
        var aliceFloor = await alice.Create<DeskAvailabilityQueries>().GetFloorAvailabilityAsync(world.FloorId, new BookingSelection(Tuesday, null, null, null));
        var aliceBooks = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));
        var managerLocations = await manager.Create<DeskAvailabilityQueries>().GetLocationsAsync();
        var managerBooks = await manager.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));

        Assert.Null(aliceLocations.FindSite(world.Site.Id));
        Assert.Null(aliceFloor);
        Assert.Equal(BookingOutcome.Forbidden, aliceBooks.Outcome);
        Assert.Equal("You do not have access to book on this site.", aliceBooks.Message);
        Assert.NotNull(managerLocations.FindSite(world.Site.Id));
        Assert.True(managerBooks.Succeeded, managerBooks.Message);
    }

    [Fact]
    public async Task UserGrant_UntilFurtherNotice_LetsTheUserSeeAndBook_OthersStayOut()
    {
        var world = await ArrangeAsync();
        await GrantAsync(SiteAccessGrant.ForUser(world.Site.Id, world.Alice.Id));
        await using var alice = Act(world.Alice);
        await using var bob = Act(world.Bob);

        var aliceLocations = await alice.Create<DeskAvailabilityQueries>().GetLocationsAsync();
        var aliceBooks = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));
        var bobBooks = await bob.Service.CreateAsync(new(world.Desk2.Id, BookingRequest.FullDay(Tuesday)));

        Assert.NotNull(aliceLocations.FindSite(world.Site.Id));
        Assert.True(aliceBooks.Succeeded, aliceBooks.Message);
        Assert.Equal(BookingOutcome.Forbidden, bobBooks.Outcome);
    }

    [Fact]
    public async Task UserGrant_WithLastDay_AllowsBookingsThroughThatDay_NotAfter_AndEndsAfterIt()
    {
        var world = await ArrangeAsync();
        await GrantAsync(SiteAccessGrant.ForUser(world.Site.Id, world.Alice.Id, Wednesday));
        await using var alice = Act(world.Alice);

        var onLastDay = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Wednesday)));
        var afterLastDay = await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Thursday)));
        var availabilityAfter = await alice.Create<DeskAvailabilityQueries>()
            .GetFloorAvailabilityAsync(world.FloorId, new BookingSelection(Thursday, BookingSlot.FullDay, null, null));

        Assert.True(onLastDay.Succeeded, onLastDay.Message);
        Assert.Equal(BookingOutcome.PolicyViolation, afterLastDay.Outcome);
        var violation = Assert.Single(afterLastDay.Violations);
        Assert.Equal(PolicyViolationCode.AccessEnded, violation.Code);
        Assert.Equal("Your access to this site ends on 2027-03-03. You cannot book after that day.", violation.Message);
        Assert.Contains(availabilityAfter!.Violations, v => v.Code == PolicyViolationCode.AccessEnded);

        // Once the last day has passed (site-local), the site is gone for her.
        _clock.UtcNow = new DateTimeOffset(2027, 3, 3, 23, 30, 0, TimeSpan.Zero); // Thursday 00:30 in Stockholm
        await using var later = Act(world.Alice);
        Assert.Null((await later.Create<DeskAvailabilityQueries>().GetLocationsAsync()).FindSite(world.Site.Id));
    }

    [Fact]
    public async Task GroupGrant_LetsItsMembersBook_NonMembersStayOut()
    {
        var world = await ArrangeAsync();
        await GrantAsync(SiteAccessGrant.ForGroup(world.Site.Id, "OB-Alpha-Facilities")); // fake directory: test.user2
        var (member, outsider) = (await SeededUserAsync("test.user2"), await SeededUserAsync("test.user3"));
        await using var memberActor = Act(member);
        await using var outsiderActor = Act(outsider);

        var memberBooks = await memberActor.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)));
        var outsiderBooks = await outsiderActor.Service.CreateAsync(new(world.Desk2.Id, BookingRequest.FullDay(Tuesday)));

        Assert.True(memberBooks.Succeeded, memberBooks.Message);
        Assert.Equal(BookingOutcome.Forbidden, outsiderBooks.Outcome);
    }

    [Fact]
    public async Task Reschedule_OntoAClosedSite_IsForbidden_CancelOfOwnBookingStillWorks()
    {
        var world = await ArrangeAsync();
        var other = await ArrangeAsync();
        await GrantAsync(SiteAccessGrant.ForUser(world.Site.Id, world.Alice.Id));
        await using var alice = Act(world.Alice);
        var booking = (await alice.Service.CreateAsync(new(world.Desk1.Id, BookingRequest.FullDay(Tuesday)))).Booking!;

        var moved = await alice.Service.RescheduleAsync(booking.Id, new(other.Desk1.Id, BookingRequest.FullDay(Tuesday)));
        await RevokeAllAsync(world.Site.Id);
        await using var afterRevoke = Act(world.Alice);
        var cancelled = await afterRevoke.Service.CancelAsync(booking.Id);

        Assert.Equal(BookingOutcome.Forbidden, moved.Outcome);
        Assert.True(cancelled.Succeeded, cancelled.Message);
    }

    // ---- administration ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Admin_AddsUserAndGroupGrants_Audited()
    {
        var world = await ArrangeAsync();
        await using var admin = Act(world.Admin, BookingActor.AdminOf(world.Site.Id));
        var service = admin.Create<SiteBookingAccessService>();

        var user = await service.AddUserAsync(world.Site.Id, world.Alice.DomainUsername, Wednesday);
        var group = await service.AddGroupAsync(world.Site.Id, "DOMAIN\\OB-Alpha-Staff", null);
        var listed = await service.GetAsync(world.Site.Id);

        Assert.True(user.Succeeded);
        Assert.True(group.Succeeded);
        Assert.True(group.Value!.VerifiedInDirectory);
        Assert.Equal(2, listed.Value!.Grants.Count);
        Assert.Contains(listed.Value.Grants, g => !g.IsGroup && g.UserId == world.Alice.Id && g.LastDay == Wednesday);
        Assert.Contains(listed.Value.Grants, g => g.IsGroup && g.Name == "DOMAIN\\OB-Alpha-Staff" && g.LastDay is null);

        var grantIds = listed.Value.Grants.Select(g => g.Id.ToString()).ToList();
        var audit = await QueryAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(SiteAccessGrant) && grantIds.Contains(a.EntityId)).ToListAsync());
        Assert.Equal(2, audit.Count);
        Assert.All(audit, a => Assert.Equal(AuditActions.Created, a.Action));
        Assert.All(audit, a => Assert.Equal(world.Site.Id, a.SiteId));
    }

    [Fact]
    public async Task Admin_AddingInvalidGrants_IsRejected()
    {
        var world = await ArrangeAsync();
        await GrantAsync(SiteAccessGrant.ForUser(world.Site.Id, world.Alice.Id));
        await using var admin = Act(world.Admin, BookingActor.AdminOf(world.Site.Id));
        var service = admin.Create<SiteBookingAccessService>();

        var duplicate = await service.AddUserAsync(world.Site.Id, world.Alice.DomainUsername, null);
        var unknown = await service.AddUserAsync(world.Site.Id, "DOMAIN\\nobody.here", null);
        var pastDay = await service.AddUserAsync(world.Site.Id, world.Bob.DomainUsername, new DateOnly(2027, 2, 28));
        var noGroup = await service.AddGroupAsync(world.Site.Id, "OB-Does-Not-Exist", null);
        var badGroup = await service.AddGroupAsync(world.Site.Id, "bad/name", null);

        Assert.Contains("already has access", duplicate.Errors.Values.Single(), StringComparison.Ordinal);
        Assert.Contains("No user with this sign-in name", unknown.Errors.Values.Single(), StringComparison.Ordinal);
        Assert.Equal("The last day cannot be in the past. Remove the access instead.", pastDay.Errors["LastDay"]);
        Assert.Equal("No security group with this name was found in Active Directory.", noGroup.Errors["GroupName"]);
        Assert.False(badGroup.Succeeded);
        Assert.Equal(1, await QueryAsync(db => db.SiteAccessGrants.CountAsync(g => g.SiteId == world.Site.Id)));
    }

    [Fact]
    public async Task Admin_OfAnotherSite_SiteManagerAndRegularUser_AreForbidden()
    {
        var world = await ArrangeAsync();
        var other = await ArrangeAsync();
        await GrantAsync(SiteAccessGrant.ForUser(world.Site.Id, world.Alice.Id));
        var grantId = await QueryAsync(db => db.SiteAccessGrants.Where(g => g.SiteId == world.Site.Id).Select(g => g.Id).SingleAsync());

        foreach (var (user, claims) in new[]
                 {
                     (other.Admin, BookingActor.AdminOf(other.Site.Id)),
                     (world.Manager, BookingActor.ManagerOf(world.Site.Id)),
                     (world.Bob, Array.Empty<System.Security.Claims.Claim>()),
                 })
        {
            await using var actor = Act(user, claims);
            var service = actor.Create<SiteBookingAccessService>();
            Assert.Equal(AdminOutcome.Forbidden, (await service.GetAsync(world.Site.Id)).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.AddUserAsync(world.Site.Id, world.Bob.DomainUsername, null)).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.AddGroupAsync(world.Site.Id, "OB-Alpha-Staff", null)).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.SetLastDayAsync(grantId, Wednesday, true)).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.RemoveAsync(grantId, true)).Outcome);
        }

        Assert.Equal(1, await QueryAsync(db => db.SiteAccessGrants.CountAsync(g => g.SiteId == world.Site.Id && g.LastDay == null)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Admin_RemovesAUserGrant_FutureBookingsKeptOrCancelledAsChosen(bool cancel)
    {
        var world = await ArrangeAsync();
        await GrantAsync(SiteAccessGrant.ForUser(world.Site.Id, world.Alice.Id));
        var booking = await BookAsync(world.Alice, world.Desk1.Id, Wednesday);
        var grantId = await QueryAsync(db => db.SiteAccessGrants.Where(g => g.SiteId == world.Site.Id).Select(g => g.Id).SingleAsync());
        await using var admin = Act(world.Admin, BookingActor.AdminOf(world.Site.Id));

        var result = await admin.Create<SiteBookingAccessService>().RemoveAsync(grantId, cancel);

        Assert.True(result.Succeeded);
        Assert.Equal(cancel ? 1 : 0, result.Value!.CancelledBookings);
        var status = await QueryAsync(db => db.Bookings.Where(b => b.Id == booking).Select(b => b.Status).SingleAsync());
        Assert.Equal(cancel ? BookingStatus.Cancelled : BookingStatus.Active, status);
        Assert.False(await QueryAsync(db => db.SiteAccessGrants.AnyAsync(g => g.Id == grantId)));
        Assert.Equal(AuditActions.Deleted, (await AuditAsync(nameof(SiteAccessGrant), grantId)).Last().Action);
        if (cancel)
        {
            Assert.Equal(AuditActions.BookingCancelled, (await AuditAsync(nameof(Booking), booking)).Last().Action);
        }
    }

    [Fact]
    public async Task Admin_RemovesAGroupGrant_WithCancel_OnlyBookingsWithoutOtherAccessAreCancelled()
    {
        var world = await ArrangeAsync();
        await GrantAsync(SiteAccessGrant.ForGroup(world.Site.Id, "Domain Users")); // everyone (fake directory)
        await GrantAsync(SiteAccessGrant.ForUser(world.Site.Id, world.Alice.Id)); // Alice also on her own
        var aliceBooking = await BookAsync(world.Alice, world.Desk1.Id, Wednesday);
        var bobBooking = await BookAsync(world.Bob, world.Desk2.Id, Wednesday);
        var managerBooking = await BookAsync(world.Manager, world.Desk1.Id, Thursday);
        var groupId = await QueryAsync(db => db.SiteAccessGrants.Where(g => g.SiteId == world.Site.Id && g.NormalizedGroupName != null).Select(g => g.Id).SingleAsync());
        await AssignManagerAsync(world.Manager.Id, world.Site.Id);
        await using var admin = Act(world.Admin, BookingActor.AdminOf(world.Site.Id));

        var result = await admin.Create<SiteBookingAccessService>().RemoveAsync(groupId, cancelBookings: true);

        Assert.Equal(1, result.Value!.CancelledBookings);
        Assert.Equal(BookingStatus.Active, await StatusAsync(aliceBooking));   // own user grant
        Assert.Equal(BookingStatus.Cancelled, await StatusAsync(bobBooking));  // only had the group
        Assert.Equal(BookingStatus.Active, await StatusAsync(managerBooking)); // manages the site
    }

    [Fact]
    public async Task Admin_SetsALastDay_WithCancel_CancelsOnlyBookingsAfterIt()
    {
        var world = await ArrangeAsync();
        await GrantAsync(SiteAccessGrant.ForUser(world.Site.Id, world.Alice.Id));
        var wednesday = await BookAsync(world.Alice, world.Desk1.Id, Wednesday);
        var thursday = await BookAsync(world.Alice, world.Desk1.Id, Thursday);
        var grantId = await QueryAsync(db => db.SiteAccessGrants.Where(g => g.SiteId == world.Site.Id).Select(g => g.Id).SingleAsync());
        await using var admin = Act(world.Admin, BookingActor.AdminOf(world.Site.Id));

        var result = await admin.Create<SiteBookingAccessService>().SetLastDayAsync(grantId, Wednesday, cancelBookings: true);

        Assert.Equal(1, result.Value!.CancelledBookings);
        Assert.Equal(BookingStatus.Active, await StatusAsync(wednesday));
        Assert.Equal(BookingStatus.Cancelled, await StatusAsync(thursday));
        Assert.Equal(Wednesday, await QueryAsync(db => db.SiteAccessGrants.Where(g => g.Id == grantId).Select(g => g.LastDay).SingleAsync()));
        Assert.Equal(AuditActions.Modified, (await AuditAsync(nameof(SiteAccessGrant), grantId)).Last().Action);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Guid FloorId, Desk Desk1, Desk Desk2, User Alice, User Bob, User Manager, User Admin);

    /// <summary>A fresh site <b>without</b> access grants (closed), two desks, users and a Site Admin.</summary>
    private async Task<World> ArrangeAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 2);
        foreach (var grant in db.SiteAccessGrants.Local.Where(g => g.SiteId == site.Id).ToList())
        {
            db.SiteAccessGrants.Remove(grant); // TestData opens test sites to everyone – these tests need closed ones
        }

        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var admin = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteAdmin(admin.Id, site.Id));
        var world = new World(site, area.FloorId, desks[0], desks[1], TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db), admin);
        await db.SaveChangesAsync();
        return world;
    }

    private BookingActor Act(User user, params System.Security.Claims.Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);

    private async Task<Guid> BookAsync(User user, Guid deskId, DateOnly day)
    {
        await using var actor = Act(user);
        var result = await actor.Service.CreateAsync(new(deskId, BookingRequest.FullDay(day)));
        Assert.True(result.Succeeded, result.Message);
        return result.Booking!.Id;
    }

    private Task<BookingStatus> StatusAsync(Guid bookingId) =>
        QueryAsync(db => db.Bookings.Where(b => b.Id == bookingId).Select(b => b.Status).SingleAsync());

    private async Task GrantAsync(SiteAccessGrant grant)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.SiteAccessGrants.Add(grant);
        await db.SaveChangesAsync();
    }

    private async Task RevokeAllAsync(Guid siteId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.SiteAccessGrants.RemoveRange(await db.SiteAccessGrants.Where(g => g.SiteId == siteId).ToListAsync());
        await db.SaveChangesAsync();
    }

    private async Task AssignManagerAsync(Guid userId, Guid siteId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteManager(userId, siteId));
        await db.SaveChangesAsync();
    }

    private Task<User> SeededUserAsync(string name) =>
        QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.DomainUsername == "DOMAIN\\" + name));

    private Task<List<AuditEntry>> AuditAsync(string entityType, Guid id) =>
        QueryAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == entityType && a.EntityId == id.ToString())
            .OrderBy(a => a.Id)
            .ToListAsync());

    private async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await query(db);
    }
}
