using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Policies;
using OfficeBooking.E2E.Tests.Fixtures;
using OfficeBooking.Integration.Tests.Fixtures;
using static Microsoft.Playwright.Assertions;

namespace OfficeBooking.E2E.Tests;

/// <summary>
/// A user books a free desk in the grid (dialog), sees it on "My bookings", cancels it there (dialog) and the desk is
/// free again – on a desktop and on a phone-sized screen.
/// </summary>
[Collection(E2ECollection.Name)]
[Trait("Category", "E2E")]
public class BookAndCancelTests(E2EAppFactory app)
{
    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    [Theory]
    [InlineData("desktop")]
    [InlineData("mobile")]
    public async Task User_BooksAFreeDesk_ThenCancelsItFromMyBookings(string screen)
    {
        var (siteName, floorId, deskId, user) = await ArrangeSiteAndUserAsync();
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm")).DateTime).AddDays(2);
        var grid = $"/?floor={floorId}&date={day:yyyy-MM-dd}&slot=FullDay";
        await using var session = await app.NewSessionAsync(user, screen == "mobile" ? E2ESettings.Mobile : null);
        var page = session.Page;

        // Book: click the free desk → dialog → "Book desk".
        Assert.Equal(200, await session.GotoAsync(grid));
        await Expect(page.GetByTestId("booking-summary")).ToContainTextAsync(siteName);
        var desk = page.Locator("[data-testid=desk][data-desk-code=D01]");
        await Expect(desk).ToHaveAttributeAsync("data-status", "free");
        await desk.ClickAsync();
        var modal = page.GetByTestId("book-modal");
        await Expect(modal).ToBeVisibleAsync();
        await modal.GetByTestId("modal-book").ClickAsync();

        await Expect(page.Locator(".ob-toast-success")).ToContainTextAsync("Desk D01 booked for");
        await Expect(page.Locator("[data-testid=desk][data-desk-code=D01]")).ToHaveAttributeAsync("data-status", "mine");
        await Expect(page.GetByTestId("own-booking")).ToBeVisibleAsync();
        Assert.Equal(1, await CountActiveBookingsAsync(deskId));

        // Cancel from "My bookings": Cancel → dialog → "Cancel booking".
        await session.GotoAsync("/MyBookings");
        var booking = page.GetByTestId("booking").Filter(new() { HasText = "D01" });
        await Expect(booking).ToHaveCountAsync(1);
        await booking.GetByTestId("cancel").ClickAsync();
        var cancelModal = page.GetByTestId("cancel-modal");
        await Expect(cancelModal).ToBeVisibleAsync();
        await Expect(cancelModal).ToContainTextAsync("D01");
        await cancelModal.GetByTestId("modal-cancel").ClickAsync();

        await Expect(page.Locator(".ob-toast-success")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("my-bookings-empty")).ToBeVisibleAsync();
        await page.GetByTestId("tab-history").ClickAsync();
        await Expect(page.GetByTestId("booking").Filter(new() { HasText = "D01" }).GetByTestId("cancelled-info")).ToBeVisibleAsync();
        Assert.Equal(0, await CountActiveBookingsAsync(deskId));

        // The desk is free again for everyone.
        await session.GotoAsync(grid);
        await Expect(page.Locator("[data-testid=desk][data-desk-code=D01]")).ToHaveAttributeAsync("data-status", "free");
        session.AssertNoConsoleErrors();
    }

    [Fact]
    public async Task DeskBookedByAnotherUser_IsShownAsBooked_AndCannotBeClicked()
    {
        var (_, floorId, deskId, alice) = await ArrangeSiteAndUserAsync();
        string bob;
        await using (var scope = app.CreateDbScope(out var db))
        {
            bob = TestData.AddUser(db).DomainUsername;
            await db.SaveChangesAsync();
        }

        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var grid = $"/?floor={floorId}&date={day}&slot=FullDay";
        await using var aliceSession = await app.NewSessionAsync(alice);
        await aliceSession.GotoAsync(grid);
        await aliceSession.Page.Locator("[data-testid=desk][data-desk-code=D01]").ClickAsync();
        await aliceSession.Page.GetByTestId("book-modal").GetByTestId("modal-book").ClickAsync();
        await Expect(aliceSession.Page.Locator(".ob-toast-success")).ToBeVisibleAsync();

        await using var bobSession = await app.NewSessionAsync(bob);
        await bobSession.GotoAsync(grid);
        var desk = bobSession.Page.Locator("[data-testid=desk][data-desk-code=D01]");
        await Expect(desk).ToHaveAttributeAsync("data-status", "booked");
        Assert.Null(await desk.GetAttributeAsync("data-ob-book")); // not a booking button
        Assert.Equal(1, await CountActiveBookingsAsync(deskId));
        aliceSession.AssertNoConsoleErrors();
        bobSession.AssertNoConsoleErrors();
    }

    private async Task<(string SiteName, Guid FloorId, Guid DeskId, string User)> ArrangeSiteAndUserAsync()
    {
        await using var scope = app.CreateDbScope(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 3);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var user = TestData.AddUser(db);
        await db.SaveChangesAsync();
        return (site.Name, area.FloorId, desks[0].Id, user.DomainUsername);
    }

    private async Task<int> CountActiveBookingsAsync(Guid deskId)
    {
        await using var scope = app.CreateDbScope(out var db);
        return await db.Bookings.CountAsync(b => b.DeskId == deskId && b.Status == BookingStatus.Active);
    }
}
