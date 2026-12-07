using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Bookings;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Bookings;

/// <summary>
/// Site bookings list and site users (T17n, ADR-049): who may see them (allowed + forbidden), the filters and paging, how
/// users reach the site (group, own grant, role, unverified when the directory is down), and moving someone else's
/// booking as a manager.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class SiteBookingsQueryTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 2027-03-01 08:00 in Stockholm (CET).</summary>
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 7, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Today = new(2027, 3, 1);
    private static readonly DateOnly Tuesday = new(2027, 3, 2);
    private static readonly DateOnly NextMonday = new(2027, 3, 8);
    private static readonly DateOnly InTwoWeeks = new(2027, 3, 15);

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: TimeSpan.FromHours(48));

    private readonly FakeClock _clock = new(Now);

    // ---- who may see the list ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("manager")]
    [InlineData("admin")]
    [InlineData("global")]
    public async Task Bookings_ManagersOfTheSite_SeeEveryBooking_IncludingGuestsAndColleagues(string role)
    {
        var world = await ArrangeAsync();
        await BookAsync(world, world.Alice, world.Desks[0], Tuesday);
        await using (var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            Assert.True((await manager.Service.CreateAsync(new(world.Desks[1].Id, BookingRequest.FullDay(Tuesday), world.Bob.Id, new GuestInput("Jane Doe", "Example Corp")))).Succeeded);
        }

        var claims = role switch
        {
            "manager" => BookingActor.ManagerOf(world.Site.Id),
            "admin" => BookingActor.AdminOf(world.Site.Id),
            _ => BookingActor.GlobalAdmin(),
        };
        await using var viewer = Act(world.Viewer, claims);

        var result = await viewer.Create<SiteBookingsQueries>().GetBookingsAsync(new SiteBookingsFilter(world.Site.Id));

        Assert.True(result.Succeeded);
        var list = result.Value!;
        Assert.Equal(2, list.TotalCount);
        Assert.Equal(Today, list.From);
        Assert.Equal(Today.AddDays(SiteBookingsQueries.DefaultDays), list.To);
        var guest = Assert.Single(list.Items, i => i.IsGuest);
        Assert.Equal("Jane Doe", guest.GuestName);
        Assert.Equal(world.Bob.DisplayName, guest.UserName); // host
        Assert.Equal(world.Manager.DisplayName, guest.BookedBy);
        Assert.True(guest.CanChange);
        var own = Assert.Single(list.Items, i => !i.IsGuest);
        Assert.Equal(world.Alice.DisplayName, own.UserName);
        Assert.Equal(new DateTime(2027, 3, 2, 8, 0, 0), own.StartLocal); // site local time
    }

    [Fact]
    public async Task Bookings_ManagerOfAnotherSite_AndRegularUser_AreForbidden_UnknownSiteIsNotFound()
    {
        var world = await ArrangeAsync();
        await using var other = Act(world.Manager, BookingActor.ManagerOf(Guid.CreateVersion7()));
        await using var user = Act(world.Alice);

        Assert.Equal(AdminOutcome.Forbidden, (await other.Create<SiteBookingsQueries>().GetBookingsAsync(new(world.Site.Id))).Outcome);
        Assert.Equal(AdminOutcome.Forbidden, (await user.Create<SiteBookingsQueries>().GetBookingsAsync(new(world.Site.Id))).Outcome);
        Assert.Equal(AdminOutcome.NotFound, (await other.Create<SiteBookingsQueries>().GetBookingsAsync(new(Guid.CreateVersion7()))).Outcome);
    }

    // ---- filters ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Bookings_Filters_ByDateRange_Floor_Status_Search_AndUser()
    {
        var world = await ArrangeAsync();
        var (secondFloor, secondFloorId) = await AddFloorWithDeskAsync(world.Site.Id);
        await BookAsync(world, world.Alice, world.Desks[0], Tuesday);
        var cancelled = await BookAsync(world, world.Bob, world.Desks[1], Tuesday);
        await BookAsync(world, world.Bob, secondFloor, NextMonday.AddDays(1)); // outside the default range
        await using (var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            Assert.True((await manager.Service.CancelAsync(cancelled)).Succeeded);
            Assert.True((await manager.Service.CreateAsync(new(world.Desks[2].Id, BookingRequest.FullDay(Tuesday), Guest: new GuestInput("Jane Visitor", "Example Corp")))).Succeeded);
        }

        await using var viewer = Act(world.Viewer, BookingActor.ManagerOf(world.Site.Id));
        var queries = viewer.Create<SiteBookingsQueries>();
        async Task<IReadOnlyList<SiteBookingItem>> ListAsync(SiteBookingsFilter filter) => (await queries.GetBookingsAsync(filter)).Value!.Items;

        Assert.Equal(2, (await ListAsync(new(world.Site.Id))).Count); // active only, default range
        Assert.Single(await ListAsync(new(world.Site.Id, Status: SiteBookingStatusFilter.Cancelled)));
        Assert.Equal(3, (await ListAsync(new(world.Site.Id, Status: SiteBookingStatusFilter.All))).Count);
        Assert.Equal(3, (await ListAsync(new(world.Site.Id, Today, InTwoWeeks))).Count);
        Assert.Single(await ListAsync(new(world.Site.Id, Today, InTwoWeeks, secondFloorId)));
        Assert.Empty(await ListAsync(new(world.Site.Id, NextMonday.AddDays(2), InTwoWeeks)));

        var byName = Assert.Single(await ListAsync(new(world.Site.Id, Search: world.Alice.DisplayName[^6..].ToLowerInvariant())));
        Assert.Equal(world.Alice.Id, byName.UserId);
        Assert.Single(await ListAsync(new(world.Site.Id, Search: "visitor")));
        Assert.Single(await ListAsync(new(world.Site.Id, Search: "EXAMPLE corp")));
        Assert.All(await ListAsync(new(world.Site.Id, Today, InTwoWeeks, Status: SiteBookingStatusFilter.All, UserId: world.Bob.Id)),
            b => Assert.Equal(world.Bob.Id, b.UserId));

        // Swapped dates are put in order; an unknown floor is ignored.
        var swapped = (await queries.GetBookingsAsync(new(world.Site.Id, InTwoWeeks, Today, Guid.CreateVersion7()))).Value!;
        Assert.Equal((Today, InTwoWeeks, (Guid?)null), (swapped.From, swapped.To, swapped.FloorId));
    }

    /// <summary>PT-007: the user filter names only people the viewer may see on this site – not any user id.</summary>
    [Fact]
    public async Task Bookings_UserFilter_NamesOnlyPeopleInTheViewersScope()
    {
        var world = await ArrangeAsync();
        var otherSite = await ArrangeAsync();
        await BookAsync(world, world.Alice, world.Desks[0], Tuesday);
        await BookAsync(world, world.Bob, world.Desks[1], Tuesday);
        await BookAsync(otherSite, otherSite.Alice, otherSite.Desks[0], Tuesday); // a user of another site only

        async Task<string?> NameAsync(BookingActor viewer, Guid userId) =>
            (await viewer.Create<SiteBookingsQueries>().GetBookingsAsync(new(world.Site.Id, UserId: userId))).Value!.UserName;

        await using (var manager = Act(world.Viewer, BookingActor.ManagerOf(world.Site.Id)))
        {
            Assert.Equal(world.Alice.DisplayName, await NameAsync(manager, world.Alice.Id));
            Assert.Null(await NameAsync(manager, otherSite.Alice.Id));
            Assert.Null(await NameAsync(manager, Guid.CreateVersion7()));
        }

        // Group Manager (team-only view): team members only, even when someone else has bookings on the site.
        System.Security.Claims.Claim[] groupManager =
        [
            new(AppClaimTypes.Role, AppRoles.GroupManager),
            new(AppClaimTypes.TeamSite, world.Site.Id.ToString()),
            new(AppClaimTypes.TeamMember, ClaimsPrincipalExtensions.TeamMemberValue(world.Site.Id, world.Alice.Id)),
        ];
        await using var teamLead = Act(world.Viewer, groupManager);
        Assert.Equal(world.Alice.DisplayName, await NameAsync(teamLead, world.Alice.Id));
        Assert.Null(await NameAsync(teamLead, world.Bob.Id));
        Assert.Null(await NameAsync(teamLead, otherSite.Alice.Id));
    }

    [Fact]
    public async Task Bookings_ArePaged()
    {
        var world = await ArrangeAsync();
        var users = new List<User>();
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            for (var i = 0; i < SiteBookingsQueries.PageSize + 2; i++)
            {
                users.Add(TestData.AddUser(db));
            }

            await db.SaveChangesAsync();
        }

        var day = Tuesday;
        foreach (var user in users)
        {
            await BookAsync(world, user, world.Desks[0], day);
            day = day.AddDays(1);
        }

        await using var viewer = Act(world.Viewer, BookingActor.ManagerOf(world.Site.Id));
        var second = (await viewer.Create<SiteBookingsQueries>().GetBookingsAsync(new(world.Site.Id, Today, Today.AddDays(60), Page: 2))).Value!;

        Assert.Equal(SiteBookingsQueries.PageSize + 2, second.TotalCount);
        Assert.Equal((2, 2), (second.Page, second.PageCount));
        Assert.Equal(2, second.Items.Count);
        Assert.Equal(day.AddDays(-1), DateOnly.FromDateTime(second.Items[^1].StartLocal)); // ordered by time
    }

    // ---- cancel and move from the list ------------------------------------------------------------------------------

    [Fact]
    public async Task ManagedBooking_ForAManagerOfTheSite_OnlyThem()
    {
        var world = await ArrangeAsync();
        var bookingId = await BookAsync(world, world.Alice, world.Desks[0], Tuesday);

        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));
        await using var other = Act(world.Viewer, BookingActor.ManagerOf(Guid.CreateVersion7()));

        var details = await manager.Create<SiteBookingsQueries>().GetManagedBookingAsync(bookingId);
        Assert.NotNull(details);
        Assert.Equal(world.Alice.DisplayName, details.Booking.OwnerName);
        Assert.True(details.Booking.CanChange); // inside the 48 h cutoff, but managers are not bound by it
        Assert.Null(await other.Create<SiteBookingsQueries>().GetManagedBookingAsync(bookingId));
    }

    [Fact]
    public async Task Availability_WhenAManagerMovesSomeoneElsesBooking_UsesTheOwnersBookings()
    {
        var world = await ArrangeAsync();
        var bookingId = await BookAsync(world, world.Alice, world.Desks[0], Tuesday);
        await BookAsync(world, world.Manager, world.Desks[1], Tuesday); // the manager's own booking at the same time

        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));
        var availability = await manager.Create<DeskAvailabilityQueries>()
            .GetFloorAvailabilityAsync(world.FloorId, new BookingSelection(Tuesday, BookingSlot.FullDay, IgnoreBookingId: bookingId));

        Assert.NotNull(availability);
        Assert.Null(availability.OwnOverlappingBooking); // not the manager's own booking
        Assert.Empty(availability.Violations);
        var desks = availability.Areas.SelectMany(a => a.Desks).ToDictionary(d => d.Id);
        Assert.Equal(DeskStatus.Free, desks[world.Desks[0].Id].Status); // the booking being moved does not block its desk

        // Someone who is neither the owner nor a manager of the site cannot have the booking ignored.
        await using var regular = Act(world.Bob);
        var forBob = await regular.Create<DeskAvailabilityQueries>()
            .GetFloorAvailabilityAsync(world.FloorId, new BookingSelection(Tuesday, BookingSlot.FullDay, IgnoreBookingId: bookingId));
        Assert.Equal(DeskStatus.Booked, forBob!.Areas.SelectMany(a => a.Desks).Single(d => d.Id == world.Desks[0].Id).Status);
    }

    [Fact]
    public async Task Move_ByManager_IgnoresTheCutoff_ByManagerOfAnotherSite_IsForbidden()
    {
        var world = await ArrangeAsync();
        var bookingId = await BookAsync(world, world.Alice, world.Desks[0], Tuesday);

        await using (var other = Act(world.Viewer, BookingActor.ManagerOf(Guid.CreateVersion7())))
        {
            var refused = await other.Service.RescheduleAsync(bookingId, new(world.Desks[1].Id, BookingRequest.FullDay(Tuesday)));
            Assert.Equal(BookingOutcome.Forbidden, refused.Outcome);
            Assert.Equal(BookingOutcome.Forbidden, (await other.Service.CancelAsync(bookingId)).Outcome);
        }

        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));
        var moved = await manager.Service.RescheduleAsync(bookingId, new(world.Desks[1].Id, BookingRequest.FullDay(Tuesday)));
        Assert.True(moved.Succeeded, moved.Message);
        Assert.Equal(world.Alice.Id, moved.Booking!.UserId);
        Assert.Equal(world.Desks[1].Id, await QueryAsync(db => db.Bookings.Where(b => b.Id == bookingId).Select(b => b.DeskId).SingleAsync()));
    }

    // ---- users who can book ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Users_ListsGroupMembers_OwnGrants_AndRoles_WithHowTheyReachTheSite()
    {
        var world = await ArrangeAsync(openToDomainUsers: false);
        var group = "OB-T17N-" + TestData.UniqueSuffix();
        var (ended, deactivated, outsider) = await AddUsersAsync(3);
        await AddAsync(db =>
        {
            db.SiteAccessGrants.Add(SiteAccessGrant.ForGroup(world.Site.Id, group, InTwoWeeks));
            db.SiteAccessGrants.Add(SiteAccessGrant.ForUser(world.Site.Id, world.Bob.Id));
            db.SiteAccessGrants.Add(SiteAccessGrant.ForUser(world.Site.Id, ended.Id, Today.AddDays(-1)));
            db.SiteAccessGrants.Add(SiteAccessGrant.ForUser(world.Site.Id, deactivated.Id));
            db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteManager(world.Manager.Id, world.Site.Id));
            db.Users.Single(u => u.Id == deactivated.Id).Deactivate(Now);
        });
        var directory = new StubDirectoryService();
        directory.SetGroups(world.Alice.ObjectSid, group);
        directory.SetGroups(world.Bob.ObjectSid, group);
        directory.SetGroups(outsider.ObjectSid, "OB-Some-Other-Group");
        await BookAsync(world, world.Alice, world.Desks[0], Tuesday);

        await using var viewer = Act(world.Viewer, BookingActor.ManagerOf(world.Site.Id));
        var list = (await viewer.Create<SiteUsersQueries>(directory).GetUsersAsync(world.Site.Id)).Value!;

        var byId = list.Items.ToDictionary(u => u.Id);
        Assert.Empty(list.UnresolvedGroups);
        Assert.Equal(new SiteReachSource(SiteReachKind.Group, "Group " + group, InTwoWeeks), Assert.Single(byId[world.Alice.Id].Sources));
        Assert.Equal(1, byId[world.Alice.Id].UpcomingBookings);
        Assert.Equal(
            [SiteReachKind.Group, SiteReachKind.UserGrant],
            byId[world.Bob.Id].Sources.Select(s => s.Kind));
        Assert.Equal("Site Manager", Assert.Single(byId[world.Manager.Id].Sources).Label);
        Assert.DoesNotContain(ended.Id, byId.Keys); // grant ended
        Assert.DoesNotContain(deactivated.Id, byId.Keys);
        Assert.DoesNotContain(outsider.Id, byId.Keys);

        var searched = (await viewer.Create<SiteUsersQueries>(directory).GetUsersAsync(world.Site.Id, world.Bob.DomainUsername[^6..])).Value!;
        Assert.Equal(world.Bob.Id, Assert.Single(searched.Items).Id);
    }

    [Fact]
    public async Task Users_WhenTheDirectoryIsDown_ReportsTheGroup_AndListsPeopleWithBookingsAsUnverified()
    {
        var world = await ArrangeAsync(openToDomainUsers: false);
        var group = "OB-T17N-" + TestData.UniqueSuffix();
        await AddAsync(db => db.SiteAccessGrants.Add(SiteAccessGrant.ForGroup(world.Site.Id, group)));
        await using (var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            Assert.True((await manager.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), world.Alice.Id))).Succeeded);
        }

        var directory = new StubDirectoryService { MembersUnavailable = true };
        await using var viewer = Act(world.Viewer, BookingActor.AdminOf(world.Site.Id));
        var list = (await viewer.Create<SiteUsersQueries>(directory).GetUsersAsync(world.Site.Id)).Value!;

        Assert.Contains(group, list.UnresolvedGroups);
        var alice = Assert.Single(list.Items, u => u.Id == world.Alice.Id);
        Assert.Equal(SiteReachKind.Unverified, Assert.Single(alice.Sources).Kind);
    }

    [Fact]
    public async Task Users_ManagerOfAnotherSite_AndRegularUser_AreForbidden()
    {
        var world = await ArrangeAsync();
        await using var other = Act(world.Manager, BookingActor.AdminOf(Guid.CreateVersion7()));
        await using var user = Act(world.Alice);

        Assert.Equal(AdminOutcome.Forbidden, (await other.Create<SiteUsersQueries>(new StubDirectoryService()).GetUsersAsync(world.Site.Id)).Outcome);
        Assert.Equal(AdminOutcome.Forbidden, (await user.Create<SiteUsersQueries>(new StubDirectoryService()).GetUsersAsync(world.Site.Id)).Outcome);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Guid FloorId, List<Desk> Desks, User Alice, User Bob, User Manager, User Viewer);

    private async Task<World> ArrangeAsync(bool openToDomainUsers = true)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 3);
        if (!openToDomainUsers)
        {
            db.SiteAccessGrants.RemoveRange(db.SiteAccessGrants.Local.Where(g => g.SiteId == site.Id).ToList());
        }

        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var world = new World(site, area.FloorId, desks, TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db));
        await db.SaveChangesAsync();
        return world;
    }

    /// <summary>A second floor with one desk on the site.</summary>
    private async Task<(Desk Desk, Guid FloorId)> AddFloorWithDeskAsync(Guid siteId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var building = Building.Create(siteId, "Building 2");
        var floor = Floor.Create(building.Id, "Floor 2");
        var area = Area.Create(floor.Id, "Area 2");
        var desk = Desk.Create(siteId, area.Id, "E01");
        db.AddRange(building, floor, area, desk);
        await db.SaveChangesAsync();
        return (desk, floor.Id);
    }

    private async Task<(User, User, User)> AddUsersAsync(int count)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var users = Enumerable.Range(0, count).Select(_ => TestData.AddUser(db)).ToList();
        await db.SaveChangesAsync();
        return (users[0], users[1], users[2]);
    }

    private async Task AddAsync(Action<Infrastructure.Persistence.AppDbContext> change)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        change(db);
        await db.SaveChangesAsync();
    }

    /// <summary>A full-day booking of <paramref name="user"/> made by a manager of the site (no access/cutoff limits).</summary>
    private async Task<Guid> BookAsync(World world, User user, Desk desk, DateOnly day)
    {
        await using var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id));
        var result = user.Id == world.Manager.Id
            ? await manager.Service.CreateAsync(new(desk.Id, BookingRequest.FullDay(day)))
            : await manager.Service.CreateAsync(new(desk.Id, BookingRequest.FullDay(day), user.Id));
        Assert.True(result.Succeeded, result.Message);
        return result.Booking!.Id;
    }

    private BookingActor Act(User user, params System.Security.Claims.Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);

    private async Task<T> QueryAsync<T>(Func<Infrastructure.Persistence.AppDbContext, Task<T>> query)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await query(db);
    }
}
