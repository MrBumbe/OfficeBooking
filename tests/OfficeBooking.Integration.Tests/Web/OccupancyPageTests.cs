using System.Globalization;
using System.Net;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Occupancy page (T17): site summary, floor detail with who sits where, the privacy setting (allowed + forbidden) and
/// date handling. Uses the real clock, so the day is relative to today on the (Stockholm) test site.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class OccupancyPageTests(PostgresWebApplicationFactory factory)
{
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    private static readonly DateOnly Today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Stockholm).DateTime);

    private static readonly DateOnly Day = Today.AddDays(2);

    private static string DayText => Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Page_ShowsSiteSummaryAndWhoSitsWhere()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync(Url(world));

        Assert.Contains("data-testid=\"site-summary\"", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"site-percent\">50 %", html, StringComparison.Ordinal); // 2 of 4 bookable desks
        Assert.Contains("data-testid=\"floor-occupied\">2 / 4", html, StringComparison.Ordinal);
        Assert.Contains("data-desk-code=\"D01\" data-status=\"booked\"", html, StringComparison.Ordinal);
        Assert.Contains("data-desk-code=\"D02\" data-status=\"mine\"", html, StringComparison.Ordinal);
        Assert.Contains("data-desk-code=\"D03\" data-status=\"free\"", html, StringComparison.Ordinal);
        Assert.Contains("data-desk-code=\"D05\" data-status=\"unavailable\"", html, StringComparison.Ordinal);
        Assert.Contains(world.Bob.DisplayName, html, StringComparison.Ordinal);
        Assert.Contains("class=\"ob-desk-time\">08:00", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/?floor={world.FloorId}&amp;date={DayText}\"", html, StringComparison.Ordinal); // book link
        Assert.DoesNotContain("data-testid=\"names-hidden\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Page_HidesNamesFromRegularUsers_WhenTheSiteHidesThem()
    {
        var world = await ArrangeAsync(showBookedBy: false);
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync(Url(world));

        Assert.Contains("data-testid=\"names-hidden\"", html, StringComparison.Ordinal);
        Assert.Contains("data-desk-code=\"D01\" data-status=\"booked\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Bob.DisplayName, html, StringComparison.Ordinal);
        Assert.Contains(">You</span>", html, StringComparison.Ordinal); // own booking is still shown
    }

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task Page_ShowsNamesToTheSitesManager_WhenTheSiteHidesThem(AppRole managerRole)
    {
        var world = await ArrangeAsync(showBookedBy: false);
        string manager;
        await using (var _ = Arrange(out var db))
        {
            var user = TestData.AddUser(db);
            db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteRole(user.Id, managerRole, world.Site.Id));
            await db.SaveChangesAsync();
            manager = user.DomainUsername;
        }

        using var client = new PageClient(factory, manager);
        var html = await client.GetPageAsync(Url(world));

        Assert.DoesNotContain("data-testid=\"names-hidden\"", html, StringComparison.Ordinal);
        Assert.Contains(world.Bob.DisplayName, html, StringComparison.Ordinal);
        Assert.Contains(world.Alice.DisplayName, html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Page_PastDay_HasNoBookLink_AndInvalidDateFallsBackToToday()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var past = await client.GetPageAsync($"/Occupancy?site={world.Site.Id}&floor={world.FloorId}&date={Today.AddDays(-3):yyyy-MM-dd}");
        var invalid = await client.GetPageAsync($"/Occupancy?site={world.Site.Id}&floor={world.FloorId}&date=not-a-date");

        Assert.DoesNotContain("data-testid=\"book-this-floor\"", past, StringComparison.Ordinal);
        Assert.Contains($"value=\"{Today:yyyy-MM-dd}\"", invalid, StringComparison.Ordinal);
        Assert.Contains("(today)", invalid, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Page_SharesTheRememberedDayWithTheBookingPage_BothWays()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var later = Day.AddDays(1);

        // Booking page → occupancy (no date in the query).
        await client.GetPageAsync($"/?floor={world.FloorId}&date={later:yyyy-MM-dd}&slot=Afternoon");
        var occupancy = await client.GetPageAsync($"/Occupancy?site={world.Site.Id}&floor={world.FloorId}");

        // Occupancy → booking page: the day changes, the slot picked on the booking page stays.
        await client.GetPageAsync(Url(world));
        var booking = await client.GetPageAsync($"/?floor={world.FloorId}");

        Assert.Contains($"value=\"{later:yyyy-MM-dd}\"", occupancy, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"occupancy-day-chip\"><i class=\"bi bi-calendar-event\" aria-hidden=\"true\"></i> In 3 days", occupancy, StringComparison.Ordinal);
        Assert.Contains($"name=\"Date\" value=\"{DayText}\"", booking, StringComparison.Ordinal);
        Assert.Contains("value=\"Afternoon\" autocomplete=\"off\" checked=\"checked\"", booking, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Page_FloorOfAnotherSite_FallsBackToAFloorOfTheChosenSite()
    {
        var world = await ArrangeAsync();
        var other = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var (status, html) = await client.GetAsync($"/Occupancy?site={world.Site.Id}&floor={other.FloorId}&date={DayText}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"{world.Site.Name}</h2>", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"{world.FloorId}\" selected=\"selected\"", html, StringComparison.Ordinal);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Guid FloorId, List<Desk> Desks, User Alice, User Bob);

    /// <summary>Desks D01–D05 (D05 not bookable); Bob has D01 and Alice D02 all day on <see cref="Day"/>.</summary>
    private async Task<World> ArrangeAsync(bool showBookedBy = true)
    {
        await using var arrange = Arrange(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 5);
        site.SetShowBookedBy(showBookedBy);
        desks[4].SetBookable(false);
        var world = new World(site, area.FloorId, desks, TestData.AddUser(db), TestData.AddUser(db));
        db.Bookings.Add(Booking.Create(desks[0].Id, world.Bob.Id, Utc(Day, 8), Utc(Day, 17), DateTimeOffset.UtcNow));
        db.Bookings.Add(Booking.Create(desks[1].Id, world.Alice.Id, Utc(Day, 8), Utc(Day, 17), DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        return world;
    }

    private static DateTimeOffset Utc(DateOnly date, int hour) =>
        new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(new TimeOnly(hour, 0)), Stockholm), TimeSpan.Zero);

    private static string Url(World world) => $"/Occupancy?site={world.Site.Id}&floor={world.FloorId}&date={DayText}";

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
