using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Bookings;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Bookings;

/// <summary>
/// Group Manager rights (T27, ADR-053) against the real database: book for team members and guests (allowed) but not for
/// others or on another site (forbidden), cancel/move team bookings, names on a site that hides them, the site bookings and
/// people lists filtered to the team, the person picker, AD group members and users in several teams.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class TeamBookingTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 2027-04-05 08:00 in Stockholm (CEST).</summary>
    private static readonly DateTimeOffset Now = new(2027, 4, 5, 6, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Tuesday = new(2027, 4, 6);

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true,
        CancellationCutoff: TimeSpan.FromHours(48)); // owners can no longer change Tuesday's bookings – managers can

    private readonly FakeClock _clock = new(Now);

    // ---- booking for others ---------------------------------------------------------------------------------------

    [Fact]
    public async Task GroupManager_BooksForTeamMember_NotForOthers_NorOnAnotherSite()
    {
        var world = await ArrangeAsync();
        await using var gm = Act(world.Manager);

        var forMember = await gm.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), world.Member.Id));
        var forOutsider = await gm.Service.CreateAsync(new(world.Desks[1].Id, BookingRequest.FullDay(Tuesday), world.Outsider.Id));
        var otherSite = await gm.Service.CreateAsync(new(world.OtherDesk.Id, BookingRequest.FullDay(Tuesday), world.Member.Id));

        Assert.True(forMember.Succeeded, forMember.Message);
        Assert.Equal(world.Member.Id, forMember.Booking!.UserId);
        Assert.Equal(BookingOutcome.Forbidden, forOutsider.Outcome);
        Assert.Equal("You can only book for the members of your teams on this site.", forOutsider.Message);
        Assert.Equal(BookingOutcome.Forbidden, otherSite.Outcome);
    }

    [Fact]
    public async Task GroupManager_BooksGuests_HostedByThemselvesOrAMember_NotByOthers()
    {
        var world = await ArrangeAsync();
        await using var gm = Act(world.Manager);

        var own = await gm.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), Guest: new GuestInput("Jane Doe")));
        var member = await gm.Service.CreateAsync(new(world.Desks[1].Id, BookingRequest.FullDay(Tuesday), world.Member.Id, new GuestInput("John Doe")));
        var outsider = await gm.Service.CreateAsync(new(world.Desks[2].Id, BookingRequest.FullDay(Tuesday), world.Outsider.Id, new GuestInput("Max Doe")));

        Assert.True(own.Succeeded, own.Message);
        Assert.True(member.Succeeded, member.Message);
        Assert.Equal(BookingOutcome.Forbidden, outsider.Outcome);
    }

    [Fact]
    public async Task GroupManager_BooksForMemberWithoutSiteAccess_AndReachesTheSiteThemselves()
    {
        var world = await ArrangeAsync(openToDomainUsers: false);
        await using var gm = Act(world.Manager);

        var forMember = await gm.Service.CreateAsync(new(world.Desks[0].Id, BookingRequest.FullDay(Tuesday), world.Member.Id));
        var own = await gm.Service.CreateAsync(new(world.Desks[1].Id, BookingRequest.FullDay(Tuesday)));

        Assert.True(forMember.Succeeded, forMember.Message);
        Assert.True(own.Succeeded, own.Message); // Group Manager = site reach (like the site roles)

        await using var member = Act(world.Member);
        var self = await member.Service.CreateAsync(new(world.Desks[2].Id, BookingRequest.FullDay(Tuesday.AddDays(1))));
        Assert.Equal(BookingOutcome.Forbidden, self.Outcome); // the member still cannot book there themselves
    }

    // ---- cancel / move ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GroupManager_CancelsAndMovesTeamBookings_InsideTheCutoff_OthersAreRefused()
    {
        var world = await ArrangeAsync();
        var memberBooking = await BookAsync(world, world.Member, world.Desks[0]);
        var outsiderBooking = await BookAsync(world, world.Outsider, world.Desks[1]);
        await using var gm = Act(world.Manager);

        var moved = await gm.Service.RescheduleAsync(memberBooking, new RescheduleBookingInput(world.Desks[2].Id, BookingRequest.FullDay(Tuesday)));
        var cancelled = await gm.Service.CancelAsync(memberBooking);
        var refusedCancel = await gm.Service.CancelAsync(outsiderBooking);
        var refusedMove = await gm.Service.RescheduleAsync(outsiderBooking, new RescheduleBookingInput(world.Desks[2].Id, BookingRequest.FullDay(Tuesday)));

        Assert.True(moved.Succeeded, moved.Message);
        Assert.True(cancelled.Succeeded, cancelled.Message); // within 48 h: only a manager may
        Assert.Equal(BookingOutcome.Forbidden, refusedCancel.Outcome);
        Assert.Equal(BookingOutcome.Forbidden, refusedMove.Outcome);
        Assert.Equal(BookingStatus.Active, await QueryAsync(db => db.Bookings.Where(b => b.Id == outsiderBooking).Select(b => b.Status).SingleAsync()));
    }

    [Fact]
    public async Task GroupManager_OwnBookings_StayBoundByTheCutoff()
    {
        var world = await ArrangeAsync(managerInOwnTeam: true);
        var own = await BookAsync(world, world.Manager, world.Desks[0]);
        await using var gm = Act(world.Manager);

        var result = await gm.Service.CancelAsync(own);

        Assert.False(result.Succeeded);
        Assert.NotEqual(BookingOutcome.Forbidden, result.Outcome); // owner rules (cutoff), not a missing right
    }

    // ---- names ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task HidingSite_GroupManagerSeesTeamMembersNamesOnly()
    {
        var world = await ArrangeAsync(showBookedBy: false);
        await BookAsync(world, world.Member, world.Desks[0]);
        await BookAsync(world, world.Outsider, world.Desks[1]);
        await using var gm = Act(world.Manager);

        var floor = await gm.Create<DeskAvailabilityQueries>().GetFloorAvailabilityAsync(world.FloorId, new BookingSelection(Tuesday, BookingSlot.FullDay));
        var desks = floor!.Areas.SelectMany(a => a.Desks).ToDictionary(d => d.Code);
        var occupancy = await gm.Create<OccupancyQueries>().GetFloorOccupancyAsync(world.FloorId, Tuesday);
        var names = occupancy!.Areas.SelectMany(a => a.Desks).ToDictionary(d => d.Code, d => d.Bookings.SingleOrDefault()?.BookedBy);

        Assert.False(floor.ShowsBookedBy);
        Assert.True(floor.CanManage); // "Book for" is offered
        Assert.Equal(world.Member.DisplayName, desks["D01"].BookedBy);
        Assert.Null(desks["D02"].BookedBy);
        Assert.Equal(world.Member.DisplayName, names["D01"]);
        Assert.Null(names["D02"]);

        // A regular user sees neither name.
        await using var other = Act(world.Outsider);
        var plain = await other.Create<DeskAvailabilityQueries>().GetFloorAvailabilityAsync(world.FloorId, new BookingSelection(Tuesday, BookingSlot.FullDay));
        Assert.Null(plain!.Areas.SelectMany(a => a.Desks).Single(d => d.Code == "D01").BookedBy);
        Assert.False(plain.CanManage);
    }

    // ---- lists and picker -------------------------------------------------------------------------------------------

    [Fact]
    public async Task SiteBookings_ForGroupManager_ShowsTeamBookingsAndOwnGuestsOnly()
    {
        var world = await ArrangeAsync();
        var memberBooking = await BookAsync(world, world.Member, world.Desks[0]);
        var outsiderBooking = await BookAsync(world, world.Outsider, world.Desks[1]);
        await using (var gm = Act(world.Manager))
        {
            Assert.True((await gm.Service.CreateAsync(new(world.Desks[2].Id, BookingRequest.FullDay(Tuesday), Guest: new GuestInput("Jane Doe")))).Succeeded);
        }

        await using var viewer = Act(world.Manager);
        var queries = viewer.Create<SiteBookingsQueries>();
        var list = (await queries.GetBookingsAsync(new SiteBookingsFilter(world.Site.Id, Tuesday, Tuesday, null, SiteBookingStatusFilter.Active, null, null, 1))).Value!;

        Assert.True(list.TeamOnly);
        Assert.Equal(2, list.TotalCount);
        Assert.Contains(list.Items, i => i.Id == memberBooking);
        Assert.Contains(list.Items, i => i.GuestName == "Jane Doe");
        Assert.DoesNotContain(list.Items, i => i.Id == outsiderBooking);
        Assert.NotNull(await queries.GetManagedBookingAsync(memberBooking));
        Assert.Null(await queries.GetManagedBookingAsync(outsiderBooking));

        // Another site: forbidden.
        var other = await queries.GetBookingsAsync(new SiteBookingsFilter(world.OtherSiteId, null, null, null, SiteBookingStatusFilter.Active, null, null, 1));
        Assert.Equal(AdminOutcome.Forbidden, other.Outcome);
    }

    [Fact]
    public async Task People_ForGroupManager_ListsTeamMembers_AlsoWithoutAccess_WithTheirTeams()
    {
        var world = await ArrangeAsync(openToDomainUsers: false);
        var secondManager = await AddUserAsync();
        await AddAsync(db =>
        {
            db.SiteAccessGrants.Add(SiteAccessGrant.ForUser(world.Site.Id, world.Outsider.Id));
            var project = Team.Create(world.Site.Id, secondManager.Id, "Project X");
            db.Teams.Add(project);
            db.TeamMembers.Add(TeamMember.ForUser(project, world.Member.Id)); // Member is in two teams now
        });

        await using var gm = Act(world.Manager);
        var list = (await gm.Create<SiteUsersQueries>().GetUsersAsync(world.Site.Id)).Value!;

        Assert.True(list.TeamOnly);
        var member = Assert.Single(list.Items);
        Assert.Equal(world.Member.Id, member.Id);
        Assert.Empty(member.Sources); // no booking access of their own
        Assert.Equal(["Project X", "Sales"], member.Teams);

        // A Site Manager sees everyone who can book, with team names.
        await using var siteManager = Act(secondManager, BookingActor.ManagerOf(world.Site.Id));
        var all = (await siteManager.Create<SiteUsersQueries>().GetUsersAsync(world.Site.Id)).Value!;
        Assert.False(all.TeamOnly);
        Assert.Contains(all.Items, u => u.Id == world.Outsider.Id && u.Teams.Count == 0);

        // A regular user is forbidden.
        await using var user = Act(world.Outsider);
        Assert.Equal(AdminOutcome.Forbidden, (await user.Create<SiteUsersQueries>().GetUsersAsync(world.Site.Id)).Outcome);
    }

    [Fact]
    public async Task UserPicker_ForGroupManager_OffersTeamMembersOnly()
    {
        var world = await ArrangeAsync();
        await using var gm = Act(world.Manager);
        var lookup = gm.Resolve<IBookingUserLookup>();

        var found = await lookup.SearchAsync(world.Site.Id, "zz.test.");
        var resolved = await lookup.ResolveAsync(world.Desks[0].Id, world.Outsider.DomainUsername);

        Assert.Equal(world.Member.Id, Assert.Single(found).Id);
        Assert.Null(resolved);
        Assert.Equal(world.Member.Id, (await lookup.ResolveAsync(world.Desks[0].Id, world.Member.DomainUsername))!.Id);
        Assert.Empty(await lookup.SearchAsync(world.OtherSiteId, "zz.test."));
    }

    // ---- resolution: AD groups, several teams --------------------------------------------------------------------

    [Fact]
    public async Task Resolver_TeamMembersIncludeAdGroupMembers_AndUsersInSeveralTeamsCountForEachManager()
    {
        var world = await ArrangeAsync();
        var group = "OB-T27-" + TestData.UniqueSuffix();
        var groupMember = await AddUserAsync();
        var secondManager = await AddUserAsync();
        await AddAsync(db =>
        {
            var sales = db.Teams.Single(t => t.Id == world.TeamId);
            db.TeamMembers.Add(TeamMember.ForGroup(sales, group));
            var project = Team.Create(world.Site.Id, secondManager.Id, "Project X");
            db.Teams.Add(project);
            db.TeamMembers.Add(TeamMember.ForUser(project, world.Member.Id));
        });
        var directory = new StubDirectoryService();
        directory.SetGroups(groupMember.ObjectSid, group);

        var first = await ResolveAsync(world.Manager, directory);
        var second = await ResolveAsync(secondManager, directory);
        var outsider = await ResolveAsync(world.Outsider, directory);

        Assert.Equal(new HashSet<Guid> { world.Member.Id, groupMember.Id }, first.TeamMemberIds[world.Site.Id]);
        Assert.Equal(new HashSet<Guid> { world.Member.Id }, second.TeamMemberIds[world.Site.Id]);
        Assert.False(outsider.IsGroupManager);

        // Directory down: the group's members are missing, direct members stay.
        var down = await ResolveAsync(world.Manager, new StubDirectoryService { MembersUnavailable = true });
        Assert.Equal(new HashSet<Guid> { world.Member.Id }, down.TeamMemberIds[world.Site.Id]);
    }

    [Fact]
    public async Task Resolver_IgnoresDeactivatedMembers_AndDeactivatedManagersHaveNoTeams()
    {
        var world = await ArrangeAsync();
        await AddAsync(db => db.Users.Single(u => u.Id == world.Member.Id).Deactivate(Now));

        var access = await ResolveAsync(world.Manager, new StubDirectoryService());
        Assert.Empty(access.TeamMemberIds[world.Site.Id]);

        await AddAsync(db => db.Users.Single(u => u.Id == world.Manager.Id).Deactivate(Now));
        Assert.False((await ResolveAsync(world.Manager, new StubDirectoryService())).IsGroupManager);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Guid FloorId, List<Desk> Desks, Desk OtherDesk, Guid OtherSiteId, User Manager, User Member, User Outsider, Guid TeamId);

    /// <summary>
    /// Site with 3 desks; <c>Manager</c> owns team "Sales" with <c>Member</c>; <c>Outsider</c> is in no team. A second site
    /// (open to everyone) has one desk.
    /// </summary>
    private async Task<World> ArrangeAsync(bool openToDomainUsers = true, bool showBookedBy = true, bool managerInOwnTeam = false)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 3);
        var (otherSite, _, otherDesks) = TestData.AddSiteWithDesks(db, 1);
        if (!openToDomainUsers)
        {
            db.SiteAccessGrants.RemoveRange(db.SiteAccessGrants.Local.Where(g => g.SiteId == site.Id).ToList());
        }

        if (!showBookedBy)
        {
            site.SetShowBookedBy(false);
        }

        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(otherSite.Id, Open));
        var manager = TestData.AddUser(db);
        var member = TestData.AddUser(db);
        var outsider = TestData.AddUser(db);
        var team = Team.Create(site.Id, manager.Id, "Sales");
        db.Teams.Add(team);
        db.TeamMembers.Add(TeamMember.ForUser(team, member.Id));
        if (managerInOwnTeam)
        {
            db.TeamMembers.Add(TeamMember.ForUser(team, manager.Id));
        }

        await db.SaveChangesAsync();
        return new World(site, area.FloorId, desks, otherDesks[0], otherSite.Id, manager, member, outsider, team.Id);
    }

    /// <summary>A full-day Tuesday booking of <paramref name="user"/>, made by a Site Admin of the site.</summary>
    private async Task<Guid> BookAsync(World world, User user, Desk desk)
    {
        await using var admin = Act(world.Outsider, BookingActor.AdminOf(world.Site.Id));
        var result = await admin.Service.CreateAsync(new(desk.Id, BookingRequest.FullDay(Tuesday), user.Id));
        Assert.True(result.Succeeded, result.Message);
        return result.Booking!.Id;
    }

    private async Task<UserAccess> ResolveAsync(User user, IDirectoryService directory)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var options = scope.ServiceProvider.GetRequiredService<IOptions<AdminAccessOptions>>();
        var current = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        var resolver = new UserAccessResolver(
            db, directory, options, new TeamMembership(db, directory), NullLogger<UserAccessResolver>.Instance);
        return await resolver.ResolveAsync(new ProvisionedUser(current.Id, current.ObjectSid, current.DomainUsername, current.DisplayName, current.IsActive));
    }

    private async Task<User> AddUserAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = TestData.AddUser(db);
        await db.SaveChangesAsync();
        return user;
    }

    private async Task AddAsync(Action<Infrastructure.Persistence.AppDbContext> change)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        change(db);
        await db.SaveChangesAsync();
    }

    private BookingActor Act(User user, params System.Security.Claims.Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);

    private async Task<T> QueryAsync<T>(Func<IAppDbContext, Task<T>> query)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await query(db);
    }
}
