using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// "Book a desk" page (T15): grid rendering, booking through the form (PRG + toast), the double-booking message, the
/// remembered floor and what other users can see. Uses the real clock, so dates are relative to today on the site.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class BookingPageTests(PostgresWebApplicationFactory factory)
{
    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    /// <summary>Two days ahead on the (Stockholm) test site – always bookable under <see cref="Open"/>.</summary>
    private static readonly DateOnly Day = DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm")).DateTime).AddDays(2);

    private static string DayText => Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Grid_ShowsDesksOfTheFloorWithStatusAndConfirmationDialog()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync(GridUrl(world));

        Assert.Contains($"{world.Site.Name}</h2>", html, StringComparison.Ordinal);
        Assert.Contains("data-desk-code=\"D01\" data-status=\"free\"", html, StringComparison.Ordinal);
        Assert.Contains("data-desk-code=\"D03\" data-status=\"unavailable\"", html, StringComparison.Ordinal);
        Assert.Contains($"data-ob-book=\"{world.Desks[0].Id}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"data-ob-book=\"{world.Desks[2].Id}\"", html, StringComparison.Ordinal); // not bookable
        Assert.Contains("data-testid=\"book-modal\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"{DayText}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Book_FreeDesk_CreatesBooking_AndRedirectsToTheGridWithMessage()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync(GridUrl(world));

        var post = await PostBookAsync(client, page, world, world.Desks[0].Id);

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal(GridUrl(world), post.Location);
        var booking = await SingleActiveBookingAsync(world.Desks[0].Id);
        Assert.Equal(world.Alice.Id, booking.UserId);

        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains("ob-toast-success", after, StringComparison.Ordinal);
        Assert.Contains("Desk D01 booked for", after, StringComparison.Ordinal);
        Assert.Contains("data-desk-code=\"D01\" data-status=\"mine\"", after, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"own-booking\"", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Book_DeskBookedMeanwhile_ShowsDeskAlreadyBooked_AndKeepsOneBooking()
    {
        var world = await ArrangeAsync();
        using var alice = new PageClient(factory, world.Alice.DomainUsername);
        using var bob = new PageClient(factory, world.Bob.DomainUsername);
        var alicePage = await alice.GetPageAsync(GridUrl(world));
        var bobPage = await bob.GetPageAsync(GridUrl(world)); // both see D01 as free

        Assert.Equal(HttpStatusCode.Redirect, (await PostBookAsync(alice, alicePage, world, world.Desks[0].Id)).Status);
        var late = await PostBookAsync(bob, bobPage, world, world.Desks[0].Id);

        Assert.Equal(HttpStatusCode.Redirect, late.Status);
        var after = await bob.GetPageAsync(late.Location!);
        Assert.Contains(BookingResult.DeskAlreadyBooked, after, StringComparison.Ordinal);
        Assert.Contains("ob-toast-warning", after, StringComparison.Ordinal);
        Assert.Contains("data-desk-code=\"D01\" data-status=\"booked\"", after, StringComparison.Ordinal);
        Assert.Equal(world.Alice.Id, (await SingleActiveBookingAsync(world.Desks[0].Id)).UserId);
    }

    [Fact]
    public async Task Grid_ShowsWhoBookedADesk_WhenTheSiteAllowsIt()
    {
        var world = await ArrangeAsync();
        using var alice = new PageClient(factory, world.Alice.DomainUsername);
        await PostBookAsync(alice, await alice.GetPageAsync(GridUrl(world)), world, world.Desks[0].Id);
        using var bob = new PageClient(factory, world.Bob.DomainUsername);

        var html = await bob.GetPageAsync(GridUrl(world));

        Assert.Contains("data-desk-code=\"D01\" data-status=\"booked\"", html, StringComparison.Ordinal);
        Assert.Contains(world.Alice.DisplayName, html, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Alice.DomainUsername, html, StringComparison.Ordinal); // display name only
    }

    [Fact]
    public async Task Grid_DoesNotRevealWhoBookedADesk_WhenTheSiteHidesNames()
    {
        var world = await ArrangeAsync(showBookedBy: false);
        using var alice = new PageClient(factory, world.Alice.DomainUsername);
        await PostBookAsync(alice, await alice.GetPageAsync(GridUrl(world)), world, world.Desks[0].Id);
        using var bob = new PageClient(factory, world.Bob.DomainUsername);

        var html = await bob.GetPageAsync(GridUrl(world));

        Assert.Contains("data-desk-code=\"D01\" data-status=\"booked\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Alice.DisplayName, html, StringComparison.Ordinal);
        Assert.DoesNotContain("desk-booked-by", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Book_NotBookableDesk_IsRejectedWithMessage()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync(GridUrl(world));

        var post = await PostBookAsync(client, page, world, world.Desks[2].Id); // tampered: D03 is not bookable

        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains("This desk cannot be booked right now.", after, StringComparison.Ordinal);
        Assert.Contains("ob-toast-danger", after, StringComparison.Ordinal);
        Assert.Equal(0, await CountActiveBookingsAsync(world.Desks[2].Id));
    }

    [Fact]
    public async Task Book_DateOutsidePolicy_IsRejectedWithPolicyMessage()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync(GridUrl(world));

        var tooFar = Day.AddDays(60).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var post = await client.PostAsync("/?handler=Book", page,
            ("DeskId", world.Desks[0].Id.ToString()), ("FloorId", world.FloorId.ToString()), ("Date", tooFar), ("Slot", "FullDay"));

        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains("Bookings can be made at most 30 days ahead.", after, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"booking-violations\"", after, StringComparison.Ordinal); // grid for that date says so too
        Assert.Equal(0, await CountActiveBookingsAsync(world.Desks[0].Id));
    }

    [Fact]
    public async Task Book_CustomTime_UsesTheChosenTimes()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync($"/?floor={world.FloorId}&date={DayText}&slot=Custom&start=09:30&end=11:00");
        Assert.Contains("value=\"09:30\"", page, StringComparison.Ordinal);

        var post = await client.PostAsync("/?handler=Book", page,
            ("DeskId", world.Desks[1].Id.ToString()), ("FloorId", world.FloorId.ToString()), ("Date", DayText), ("Slot", "Custom"),
            ("Start", "09:30"), ("End", "11:00"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Contains("slot=Custom&start=09%3A30&end=11%3A00", post.Location, StringComparison.Ordinal);
        var booking = await SingleActiveBookingAsync(world.Desks[1].Id);
        Assert.Equal(TimeSpan.FromMinutes(90), booking.EndUtc - booking.StartUtc);
    }

    [Fact]
    public async Task Home_RemembersTheLastFloor()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        await client.GetPageAsync($"/?floor={world.FloorId}");
        var home = await client.GetPageAsync("/");

        Assert.Contains($"{world.Site.Name}</h2>", home, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{world.FloorId}\" selected=\"selected\">", home, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_RemembersThePickedDayAndSlot_AndLabelsThatItIsNotToday()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        await client.GetPageAsync($"/?floor={world.FloorId}&date={DayText}&slot=Morning");
        var back = await client.GetPageAsync("/"); // e.g. the menu link after "My bookings"
        var again = await client.GetPageAsync($"/?floor={world.FloorId}");

        foreach (var html in new[] { back, again })
        {
            Assert.Contains($"name=\"Date\" value=\"{DayText}\"", html, StringComparison.Ordinal);
            Assert.Contains("value=\"Morning\" autocomplete=\"off\" checked=\"checked\"", html, StringComparison.Ordinal);
            Assert.Contains("data-testid=\"booking-day-chip\"><i class=\"bi bi-calendar-event\" aria-hidden=\"true\"></i> In 2 days", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Home_PickingTodayAgain_ReplacesTheRememberedDay()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        await client.GetPageAsync($"/?floor={world.FloorId}&date={DayText}&slot=FullDay");
        await client.GetPageAsync($"/?floor={world.FloorId}&date={DateText(Day.AddDays(-2))}&slot=FullDay"); // "Today"
        var back = await client.GetPageAsync("/");

        Assert.Contains($"name=\"Date\" value=\"{DateText(Day.AddDays(-2))}\"", back, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"booking-day-chip\"", back, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_ADayRememberedOnAnEarlierDay_IsIgnored()
    {
        var world = await ArrangeAsync();
        var today = Day.AddDays(-2);
        using var stale = new PageClient(factory, world.Alice.DomainUsername);
        using var fresh = new PageClient(factory, world.Alice.DomainUsername);

        var staleHtml = await stale.GetPageWithCookieAsync($"/?floor={world.FloorId}",
            Cookie(new RememberedDay(Day, BookingSlot.Morning, null, null, today.AddDays(-1))));
        var freshHtml = await fresh.GetPageWithCookieAsync($"/?floor={world.FloorId}",
            Cookie(new RememberedDay(Day, BookingSlot.Morning, null, null, today)));

        Assert.DoesNotContain($"name=\"Date\" value=\"{DayText}\"", staleHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"Morning\" autocomplete=\"off\" checked=\"checked\"", staleHtml, StringComparison.Ordinal);
        Assert.Contains($"name=\"Date\" value=\"{DayText}\"", freshHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_RememberedDayInThePastOrBeyondTheBookableRange_FallsBackToTheDefaultDay_ButKeepsTheSlot()
    {
        var world = await ArrangeAsync();
        var today = Day.AddDays(-2);
        using var past = new PageClient(factory, world.Alice.DomainUsername);
        using var beyond = new PageClient(factory, world.Alice.DomainUsername);

        var pastHtml = await past.GetPageWithCookieAsync($"/?floor={world.FloorId}",
            Cookie(new RememberedDay(today.AddDays(-1), BookingSlot.Afternoon, null, null, today))); // from the occupancy page
        var beyondHtml = await beyond.GetPageWithCookieAsync($"/?floor={world.FloorId}",
            Cookie(new RememberedDay(today.AddDays(40), null, null, null, today))); // another site books further ahead

        Assert.DoesNotContain($"name=\"Date\" value=\"{DateText(today.AddDays(-1))}\"", pastHtml, StringComparison.Ordinal);
        Assert.Contains("value=\"Afternoon\" autocomplete=\"off\" checked=\"checked\"", pastHtml, StringComparison.Ordinal);
        Assert.DoesNotContain($"name=\"Date\" value=\"{DateText(today.AddDays(40))}\"", beyondHtml, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"booking-summary\"", beyondHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_ADateInTheQuery_WinsOverTheRememberedDay()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        await client.GetPageAsync($"/?floor={world.FloorId}&date={DayText}&slot=Morning");
        var other = await client.GetPageAsync($"/?floor={world.FloorId}&date={DateText(Day.AddDays(1))}");

        Assert.Contains($"name=\"Date\" value=\"{DateText(Day.AddDays(1))}\"", other, StringComparison.Ordinal);
        Assert.Contains("value=\"Morning\" autocomplete=\"off\" checked=\"checked\"", other, StringComparison.Ordinal); // slot kept
    }

    private static string Cookie(RememberedDay day) => $"{RememberedDay.CookieName}={day.Format()}";

    [Fact]
    public async Task Home_ChangingTheSite_IgnoresAFloorOfAnotherSite()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        Guid alphaId;
        await using (var _ = Arrange(out var db))
        {
            alphaId = await db.Sites.Where(s => s.Name == "Site Alpha").Select(s => s.Id).SingleAsync();
            db.SiteAccessGrants.Add(SiteAccessGrant.ForUser(alphaId, world.Alice.Id)); // Alpha is closed to others (T17k)
            await db.SaveChangesAsync();
        }

        var html = await client.GetPageAsync($"/?site={alphaId}&floor={world.FloorId}");

        Assert.Contains("· Alpha House, Site Alpha</h2>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_UnknownFloorFallsBackToAFloorWithDesks()
    {
        using var client = new PageClient(factory, "DOMAIN\\test.user1");

        var html = await client.GetPageAsync($"/?floor={Guid.NewGuid()}");

        Assert.Contains("data-testid=\"booking-summary\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Book_WithoutAntiforgeryToken_IsRejected()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var post = await client.PostAsync("/?handler=Book", "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"bogus\"",
            ("DeskId", world.Desks[0].Id.ToString()), ("Date", DayText), ("Slot", "FullDay"));

        Assert.Equal(HttpStatusCode.BadRequest, post.Status);
        Assert.Equal(0, await CountActiveBookingsAsync(world.Desks[0].Id));
    }

    [Fact]
    public async Task DayArrows_LinkToThePreviousAndNextDay_AndAreDisabledOutsideTheBookableRange()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync(GridUrl(world));
        var today = await client.GetPageAsync($"/?floor={world.FloorId}&date={DateText(Day.AddDays(-2))}&slot=FullDay");
        var last = await client.GetPageAsync($"/?floor={world.FloorId}&date={DateText(Day.AddDays(28))}&slot=FullDay");

        Assert.Contains($"href=\"/?floor={world.FloorId}&amp;date={DateText(Day.AddDays(-1))}&amp;slot=FullDay\" title=\"Previous day\" data-testid=\"day-prev\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/?floor={world.FloorId}&amp;date={DateText(Day.AddDays(1))}&amp;slot=FullDay\" title=\"Next day\" data-testid=\"day-next\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-disabled=\"true\" data-testid=\"day-prev\"", today, StringComparison.Ordinal);
        Assert.Contains("aria-disabled=\"true\" data-testid=\"day-next\"", last, StringComparison.Ordinal); // today + 30 days
    }

    [Fact]
    public async Task BookSeveralDays_CreatesOneBookingPerDay_AndReportsTheDaysThatWereTaken()
    {
        var world = await ArrangeAsync();
        await using (var _ = Arrange(out var db))
        {
            var bobs = Booking.Create(world.Desks[0].Id, world.Bob.Id, StockholmUtc(Day.AddDays(1), 8), StockholmUtc(Day.AddDays(1), 17), DateTimeOffset.UtcNow);
            db.Bookings.Add(bobs);
            await db.SaveChangesAsync();
        }

        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync(GridUrl(world));

        var post = await client.PostAsync("/?handler=Book", page,
            ("DeskId", world.Desks[0].Id.ToString()), ("FloorId", world.FloorId.ToString()), ("Date", DayText), ("Slot", "FullDay"),
            ("Dates", DayText), ("Dates", DateText(Day.AddDays(1))), ("Dates", DateText(Day.AddDays(2))));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        await using (var _ = Arrange(out var db))
        {
            var alices = await db.Bookings.AsNoTracking()
                .Where(b => b.UserId == world.Alice.Id && b.Status == BookingStatus.Active)
                .OrderBy(b => b.StartUtc)
                .ToListAsync();
            Assert.Equal([StockholmUtc(Day, 8), StockholmUtc(Day.AddDays(2), 8)], alices.Select(b => b.StartUtc));
            Assert.All(alices, b => Assert.Equal(world.Desks[0].Id, b.DeskId));
        }

        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains("ob-toast-warning", after, StringComparison.Ordinal);
        Assert.Contains("Desk D01 booked on 2 days", after, StringComparison.Ordinal);
        Assert.Contains($"Not booked: {BookingResult.DeskAlreadyBooked} ({Day.AddDays(1).ToString("ddd d MMM", CultureInfo.InvariantCulture)})", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BookSeveralDays_OnANotBookableDesk_BooksNothing()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync(GridUrl(world));

        var post = await client.PostAsync("/?handler=Book", page,
            ("DeskId", world.Desks[2].Id.ToString()), ("FloorId", world.FloorId.ToString()), ("Date", DayText), ("Slot", "FullDay"),
            ("Dates", DayText), ("Dates", DateText(Day.AddDays(1))));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal(0, await CountActiveBookingsAsync(world.Desks[2].Id));
        Assert.Contains("ob-toast-danger", await client.GetPageAsync(post.Location!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeskDays_ReturnsTheDaysAsJson_And404ForADeskThatCannotBeBooked()
    {
        var world = await ArrangeAsync();
        await using (var _ = Arrange(out var db))
        {
            db.Bookings.Add(Booking.Create(world.Desks[0].Id, world.Bob.Id, StockholmUtc(Day, 8), StockholmUtc(Day, 17), DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var (status, json) = await client.GetAsync($"/?handler=DeskDays&desk={world.Desks[0].Id}&date={DayText}&slot=FullDay");
        var (missing, _) = await client.GetAsync($"/?handler=DeskDays&desk={world.Desks[2].Id}&date={DayText}&slot=FullDay");

        Assert.Equal(HttpStatusCode.OK, status);
        // Calendar layout (T32): weekday columns (weekends allowed by the Open policy), weeks with cells; each day carries its style, icon and accessible label.
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(["Mo", "Tu", "We", "Th", "Fr", "Sa", "Su"], doc.RootElement.GetProperty("weekdays").EnumerateArray().Select(e => e.GetString()));
        var cells = doc.RootElement.GetProperty("weeks").EnumerateArray()
            .SelectMany(w => w.GetProperty("cells").EnumerateArray())
            .ToDictionary(c => c.GetProperty("date").GetString()!);
        var booked = cells[DayText];
        Assert.Equal("booked", booked.GetProperty("css").GetString());
        Assert.Equal("bi-person-fill-x", booked.GetProperty("icon").GetString());
        Assert.Equal($"{Day.ToString("ddd d MMM", CultureInfo.InvariantCulture)} – Booked", booked.GetProperty("label").GetString());
        Assert.False(booked.GetProperty("isFree").GetBoolean());
        var next = cells[DateText(Day.AddDays(1))];
        Assert.Equal("free", next.GetProperty("css").GetString());
        Assert.True(next.GetProperty("isFree").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, missing);
    }

    [Fact]
    public async Task InlineConfirmation_OffersMoreDays_WithTheChosenDayPicked()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync($"{GridUrl(world)}&desk={world.Desks[0].Id}");

        Assert.Contains("data-testid=\"more-days-inline\"", html, StringComparison.Ordinal);
        Assert.Matches($"name=\"Dates\" id=\"inline-day-{DayText}\" value=\"{DayText}\" autocomplete=\"off\"\\s+checked=\"checked\"", html);
        Assert.Contains($"id=\"inline-day-{DateText(Day.AddDays(1))}\"", html, StringComparison.Ordinal);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private static string DateText(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset StockholmUtc(DateOnly date, int hour) => new(
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(new TimeOnly(hour, 0)), TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm")), TimeSpan.Zero);

    private sealed record World(Site Site, Guid FloorId, List<Desk> Desks, User Alice, User Bob);

    /// <summary>A fresh site (own open policy) with desks D01–D04 (D03 not bookable) and two users.</summary>
    private async Task<World> ArrangeAsync(bool showBookedBy = true)
    {
        await using var arrange = Arrange(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 4);
        site.SetShowBookedBy(showBookedBy);
        desks[2].SetBookable(false);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var world = new World(site, area.FloorId, desks, TestData.AddUser(db), TestData.AddUser(db));
        await db.SaveChangesAsync();
        return world;
    }

    private static string GridUrl(World world) => $"/?floor={world.FloorId}&date={DayText}&slot=FullDay";

    private static Task<PostResult> PostBookAsync(PageClient client, string page, World world, Guid deskId) =>
        client.PostAsync("/?handler=Book", page,
            ("DeskId", deskId.ToString()), ("FloorId", world.FloorId.ToString()), ("Date", DayText), ("Slot", "FullDay"));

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
