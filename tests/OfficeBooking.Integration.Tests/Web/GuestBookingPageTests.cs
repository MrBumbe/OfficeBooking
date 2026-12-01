using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// "Book for" on the booking page (T17m, ADR-048): managers of the site book for a colleague or an external guest; the
/// person picker; regular users neither see the options nor get through with a tampered form.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class GuestBookingPageTests(PostgresWebApplicationFactory factory)
{
    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    private static readonly DateOnly Day = DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm")).DateTime).AddDays(2);

    private static string DayText => Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task Grid_ShowsBookFor_OnlyToManagersOfTheSite(AppRole managerRole)
    {
        var world = await ArrangeAsync(managerRole);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var alice = new PageClient(factory, world.Alice.DomainUsername);

        var managerHtml = await manager.GetPageAsync(GridUrl(world));
        var aliceHtml = await alice.GetPageAsync(GridUrl(world));

        Assert.Contains("data-testid=\"book-for\"", managerHtml, StringComparison.Ordinal);
        Assert.Contains("name=\"GuestName\"", managerHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"book-for\"", aliceHtml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task Book_Guest_AsManager_CreatesGuestBooking_ShownAsGuestToOthers(AppRole managerRole)
    {
        var world = await ArrangeAsync(managerRole);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        var page = await manager.GetPageAsync(GridUrl(world));

        var post = await PostBookAsync(manager, page, world, world.Desks[0].Id,
            ("BookFor", "Guest"), ("GuestName", "Jane Doe"), ("GuestCompany", "Example Corp"));
        var second = await PostBookAsync(manager, page, world, world.Desks[1].Id,
            ("BookFor", "Guest"), ("GuestName", "John Doe"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        var after = await manager.GetPageAsync(post.Location!);
        Assert.Contains("Desk D01 booked for guest Jane Doe", after, StringComparison.Ordinal);
        var booking = await SingleActiveBookingAsync(world.Desks[0].Id);
        Assert.Equal("Jane Doe", booking.GuestName);
        Assert.Equal("Example Corp", booking.GuestCompany);
        Assert.Equal(world.Manager.Id, booking.UserId);
        Assert.Equal("John Doe", (await SingleActiveBookingAsync(world.Desks[1].Id)).GuestName); // two guest desks at once

        using var alice = new PageClient(factory, world.Alice.DomainUsername);
        var aliceHtml = await alice.GetPageAsync(GridUrl(world));
        Assert.Contains("data-desk-code=\"D01\" data-status=\"booked\"", aliceHtml, StringComparison.Ordinal);
        Assert.Contains("Guest: Jane Doe (Example Corp)", aliceHtml, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Manager.DisplayName, aliceHtml, StringComparison.Ordinal); // the host is for managers only
    }

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task Book_Colleague_AsManager_BooksForThePickedUser(AppRole managerRole)
    {
        var world = await ArrangeAsync(managerRole);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        var page = await manager.GetPageAsync(GridUrl(world));

        var post = await PostBookAsync(manager, page, world, world.Desks[0].Id,
            ("BookFor", "Colleague"), ("Person", $"{world.Bob.DisplayName} ({world.Bob.DomainUsername})"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        var booking = await SingleActiveBookingAsync(world.Desks[0].Id);
        Assert.Equal(world.Bob.Id, booking.UserId);
        Assert.Null(booking.GuestName);
    }

    [Fact]
    public async Task Book_Colleague_UnknownPerson_ShowsMessage_AndBooksNothing()
    {
        var world = await ArrangeAsync();
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        var page = await manager.GetPageAsync(GridUrl(world));

        var post = await PostBookAsync(manager, page, world, world.Desks[0].Id, ("BookFor", "Colleague"), ("Person", "DOMAIN\\nobody.here"));

        var after = await manager.GetPageAsync(post.Location!);
        Assert.Contains("Pick the colleague from the list", after, StringComparison.Ordinal);
        Assert.Equal(0, await CountActiveBookingsAsync(world.Desks[0].Id));
    }

    [Fact]
    public async Task Book_GuestOrColleague_AsRegularUser_IsRejected()
    {
        var world = await ArrangeAsync();
        using var alice = new PageClient(factory, world.Alice.DomainUsername);
        var page = await alice.GetPageAsync(GridUrl(world));

        // Tampered form: the options are not offered to regular users.
        await PostBookAsync(alice, page, world, world.Desks[0].Id, ("BookFor", "Guest"), ("GuestName", "Jane Doe"));
        await PostBookAsync(alice, page, world, world.Desks[1].Id, ("BookFor", "Colleague"), ("Person", world.Bob.DomainUsername));

        Assert.Equal(0, await CountActiveBookingsAsync(world.Desks[0].Id));
        Assert.Equal(0, await CountActiveBookingsAsync(world.Desks[1].Id));
    }

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task UsersHandler_ReturnsMatches_OnlyToManagersOfTheSite(AppRole managerRole)
    {
        var world = await ArrangeAsync(managerRole);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var alice = new PageClient(factory, world.Alice.DomainUsername);
        var term = Uri.EscapeDataString(world.Bob.DomainUsername);

        var (managerStatus, managerJson) = await manager.GetAsync($"/?handler=Users&site={world.Site.Id}&q={term}");
        var (aliceStatus, aliceJson) = await alice.GetAsync($"/?handler=Users&site={world.Site.Id}&q={term}");

        Assert.Equal(HttpStatusCode.OK, managerStatus);
        var names = JsonSerializer.Deserialize<string[]>(managerJson)!;
        Assert.Contains($"{world.Bob.DisplayName} ({world.Bob.DomainUsername})", names);
        Assert.Equal(HttpStatusCode.OK, aliceStatus);
        Assert.Empty(JsonSerializer.Deserialize<string[]>(aliceJson)!);
    }

    [Fact]
    public async Task MyBookings_HostSeesGuestBadge()
    {
        var world = await ArrangeAsync();
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        var page = await manager.GetPageAsync(GridUrl(world));
        await PostBookAsync(manager, page, world, world.Desks[0].Id, ("BookFor", "Guest"), ("GuestName", "Jane Doe"));

        var html = await manager.GetPageAsync("/MyBookings");

        Assert.Contains("data-testid=\"guest-badge\"", html, StringComparison.Ordinal);
        Assert.Contains("Guest: Jane Doe", html, StringComparison.Ordinal);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Guid FloorId, List<Desk> Desks, User Alice, User Bob, User Manager);

    private async Task<World> ArrangeAsync(AppRole managerRole = AppRole.SiteManager)
    {
        await using var arrange = Arrange(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 3);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var manager = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteRole(manager.Id, managerRole, site.Id));
        var world = new World(site, area.FloorId, desks, TestData.AddUser(db), TestData.AddUser(db), manager);
        await db.SaveChangesAsync();
        return world;
    }

    private static string GridUrl(World world) => $"/?floor={world.FloorId}&date={DayText}&slot=FullDay";

    private static Task<PostResult> PostBookAsync(PageClient client, string page, World world, Guid deskId, params (string Key, string Value)[] extra) =>
        client.PostAsync("/?handler=Book", page,
            [("DeskId", deskId.ToString()), ("FloorId", world.FloorId.ToString()), ("Date", DayText), ("Slot", "FullDay"), .. extra]);

    private async Task<Booking> SingleActiveBookingAsync(Guid deskId)
    {
        await using var arrange = Arrange(out var db);
        return await db.Bookings.AsNoTracking().SingleAsync(b => b.DeskId == deskId && b.Status == BookingStatus.Active);
    }

    private async Task<int> CountActiveBookingsAsync(Guid deskId)
    {
        await using var arrange = Arrange(out var db);
        return await db.Bookings.CountAsync(b => b.DeskId == deskId && b.Status == BookingStatus.Active);
    }

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
