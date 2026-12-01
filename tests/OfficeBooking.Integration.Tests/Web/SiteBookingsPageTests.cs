using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Site bookings and site people pages (T17n, ADR-049): who may open them (allowed + forbidden), cancel and move from the
/// list – also through tampered posts by managers of another site – and the return address of the move page.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class SiteBookingsPageTests(PostgresWebApplicationFactory factory)
{
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true,
        CancellationCutoff: TimeSpan.FromDays(10)); // owners could no longer change the bookings – managers can

    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    private static readonly DateOnly Day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Stockholm).DateTime).AddDays(2);

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task Pages_AreOpenToManagersAdminsOfTheSite_AndGlobalAdmins_ForbiddenForOthers(AppRole managerRole)
    {
        var world = await ArrangeAsync(managerRole);
        await BookAsync(world.Desks[0].Id, world.Alice.Id, guest: null);
        var bookings = $"/Admin/Bookings?site={world.Site.Id}";
        var people = $"/Admin/Bookings/People?site={world.Site.Id}";

        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var admin = new PageClient(factory, world.Admin.DomainUsername);
        using var global = new PageClient(factory, GlobalAdmin);
        using var otherManager = new PageClient(factory, world.OtherManager.DomainUsername);
        using var alice = new PageClient(factory, world.Alice.DomainUsername);

        var list = await manager.GetPageAsync(bookings);
        Assert.Contains("data-testid=\"site-booking\"", list, StringComparison.Ordinal);
        Assert.Contains(world.Alice.DisplayName, list, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"site-booking-cancel\"", list, StringComparison.Ordinal); // inside the cutoff, still changeable
        Assert.Contains("data-testid=\"site-person\"", await manager.GetPageAsync(people), StringComparison.Ordinal);
        Assert.Contains("Site bookings", await manager.GetPageAsync("/Admin"), StringComparison.Ordinal);

        foreach (var path in new[] { bookings, people })
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(path)).Status);
            Assert.Equal(HttpStatusCode.OK, (await global.GetAsync(path)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await otherManager.GetAsync(path)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await alice.GetAsync(path)).Status);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/Admin/Bookings?site={Guid.CreateVersion7()}")).Status);
    }

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task People_ShowsHowUsersReachTheSite_AndLinksToTheirBookings(AppRole managerRole)
    {
        var world = await ArrangeAsync(managerRole);
        await using (var arrange = Arrange(out var db))
        {
            db.SiteAccessGrants.Add(SiteAccessGrant.ForUser(world.Site.Id, world.Alice.Id));
            await db.SaveChangesAsync();
        }

        await BookAsync(world.Desks[0].Id, world.Alice.Id, guest: null);
        await BookAsync(world.Desks[1].Id, world.Bob.Id, guest: null);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);

        var html = await manager.GetPageAsync($"/Admin/Bookings/People?site={world.Site.Id}&q={Uri.EscapeDataString(world.Alice.DomainUsername)}");

        Assert.Contains(world.Alice.DisplayName, html, StringComparison.Ordinal);
        Assert.Contains(">Own access<", html, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "data-testid=\"site-person\"")); // filtered by the search
        Assert.DoesNotContain("/Admin/Users/Details", html, StringComparison.Ordinal); // Site Managers cannot open user admin

        var filtered = await manager.GetPageAsync($"/Admin/Bookings?site={world.Site.Id}&user={world.Alice.Id}");
        Assert.Contains("data-testid=\"filter-user\"", filtered, StringComparison.Ordinal);
        Assert.Contains(world.Alice.DisplayName, filtered, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Bob.DisplayName, filtered, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task Cancel_AsManagerOfTheSite_CancelsAGuestBooking_ManagerOfAnotherSiteIsRefused(AppRole managerRole)
    {
        var world = await ArrangeAsync(managerRole);
        var bookingId = await BookAsync(world.Desks[0].Id, world.Bob.Id, guest: "Jane Doe");
        var path = $"/Admin/Bookings?site={world.Site.Id}";

        using var other = new PageClient(factory, world.OtherManager.DomainUsername);
        await BookAsync(world.OtherDeskId, world.Bob.Id, guest: null); // gives the other list a form (antiforgery token)
        var otherPage = await other.GetPageAsync($"/Admin/Bookings?site={world.OtherSiteId}");
        var refused = await other.PostAsync($"/Admin/Bookings?handler=Cancel&site={world.OtherSiteId}", otherPage, ("bookingId", bookingId.ToString()));
        Assert.Equal(HttpStatusCode.Redirect, refused.Status);
        Assert.Contains("You can only change your own bookings.", await other.GetPageAsync(refused.Location!), StringComparison.Ordinal);
        Assert.Equal(BookingStatus.Active, await StatusAsync(bookingId));

        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        var page = await manager.GetPageAsync(path);
        Assert.Contains("Guest: Jane Doe", page, StringComparison.Ordinal);
        var cancelled = await manager.PostAsync($"/Admin/Bookings?handler=Cancel&site={world.Site.Id}&status=All", page,
            ("bookingId", bookingId.ToString()));

        Assert.Equal(HttpStatusCode.Redirect, cancelled.Status);
        Assert.Contains("status=All", cancelled.Location, StringComparison.Ordinal); // back to the same filter
        var after = await manager.GetPageAsync(cancelled.Location!);
        Assert.Contains("Booking of desk D01", after, StringComparison.Ordinal);
        Assert.Equal(BookingStatus.Cancelled, await StatusAsync(bookingId));
    }

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task Move_FromTheList_AsManager_MovesSomeoneElsesBooking_AndReturnsToTheList(AppRole managerRole)
    {
        var world = await ArrangeAsync(managerRole);
        var bookingId = await BookAsync(world.Desks[0].Id, world.Alice.Id, guest: null);
        var returnUrl = $"/Admin/Bookings?site={world.Site.Id}&status=All";
        var path = $"/MyBookings/Reschedule/{bookingId}?returnUrl={Uri.EscapeDataString(returnUrl)}";

        using var other = new PageClient(factory, world.OtherManager.DomainUsername);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).Status);

        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        var page = await manager.GetPageAsync(path);
        Assert.Contains($"Booked for {world.Alice.DisplayName}", page, StringComparison.Ordinal);
        Assert.Contains("data-desk-code=\"D01\" data-status=\"free\"", page, StringComparison.Ordinal); // the moved booking does not block

        // The other site's manager cannot post the move either.
        await BookAsync(world.OtherDeskId, world.Bob.Id, guest: null); // gives the other list a form (antiforgery token)
        var otherPage = await other.GetPageAsync($"/Admin/Bookings?site={world.OtherSiteId}");
        var refused = await other.PostAsync($"/MyBookings/Reschedule/{bookingId}?handler=Move", otherPage, MoveFields(world, world.Desks[1].Id, page));
        Assert.Equal(HttpStatusCode.Redirect, refused.Status);
        Assert.Equal(world.Desks[0].Id, await DeskOfAsync(bookingId));

        var moved = await manager.PostAsync($"/MyBookings/Reschedule/{bookingId}?handler=Move&returnUrl={Uri.EscapeDataString(returnUrl)}", page,
            MoveFields(world, world.Desks[1].Id, page));
        Assert.Equal(HttpStatusCode.Redirect, moved.Status);
        Assert.Equal(returnUrl, moved.Location);
        Assert.Equal(world.Desks[1].Id, await DeskOfAsync(bookingId));
        Assert.Contains("Booking moved to desk D02", await manager.GetPageAsync(moved.Location!), StringComparison.Ordinal);

        // An outside return address is ignored.
        var external = await manager.PostAsync($"/MyBookings/Reschedule/{bookingId}?handler=Move&returnUrl={Uri.EscapeDataString("https://evil.example/")}", page,
            MoveFields(world, world.Desks[2].Id, await manager.GetPageAsync(path)));
        Assert.Equal("/MyBookings", external.Location);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Guid FloorId, List<Desk> Desks, User Alice, User Bob, User Manager, User Admin, User OtherManager, Guid OtherSiteId, Guid OtherDeskId);

    /// <summary>Site with 3 desks; <c>Manager</c> holds <paramref name="managerRole"/> (Site Manager or Power User, ADR-053).</summary>
    private async Task<World> ArrangeAsync(AppRole managerRole = AppRole.SiteManager)
    {
        await using var arrange = Arrange(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 3);
        var (otherSite, _, otherDesks) = TestData.AddSiteWithDesks(db, 1);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var manager = TestData.AddUser(db);
        var admin = TestData.AddUser(db);
        var otherManager = TestData.AddUser(db);
        db.UserRoleAssignments.AddRange(
            UserRoleAssignment.GrantSiteRole(manager.Id, managerRole, site.Id),
            UserRoleAssignment.GrantSiteAdmin(admin.Id, site.Id),
            UserRoleAssignment.GrantSiteRole(otherManager.Id, managerRole, otherSite.Id));
        var world = new World(site, area.FloorId, desks, TestData.AddUser(db), TestData.AddUser(db), manager, admin, otherManager, otherSite.Id, otherDesks[0].Id);
        await db.SaveChangesAsync();
        return world;
    }

    /// <summary>A full-day booking on <see cref="Day"/> (08–17 Stockholm), saved directly.</summary>
    private async Task<Guid> BookAsync(Guid deskId, Guid userId, string? guest)
    {
        await using var arrange = Arrange(out var db);
        var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(Day.ToDateTime(new TimeOnly(8, 0)), Stockholm), TimeSpan.Zero);
        var end = start.AddHours(9);
        var booking = guest is null
            ? Booking.Create(deskId, userId, start, end, DateTimeOffset.UtcNow)
            : Booking.CreateForGuest(deskId, userId, guest, null, start, end, DateTimeOffset.UtcNow);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking.Id;
    }

    private static (string Key, string Value)[] MoveFields(World world, Guid deskId, string reschedulePage) =>
    [
        ("DeskId", deskId.ToString()),
        ("FloorId", world.FloorId.ToString()),
        ("Date", Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        ("Slot", "FullDay"),
        ("RowVersion", PageClient.RowVersionIn(reschedulePage)),
    ];

    private async Task<BookingStatus> StatusAsync(Guid bookingId)
    {
        await using var arrange = Arrange(out var db);
        return await db.Bookings.Where(b => b.Id == bookingId).Select(b => b.Status).SingleAsync();
    }

    private async Task<Guid> DeskOfAsync(Guid bookingId)
    {
        await using var arrange = Arrange(out var db);
        return await db.Bookings.Where(b => b.Id == bookingId).Select(b => b.DeskId).SingleAsync();
    }

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
