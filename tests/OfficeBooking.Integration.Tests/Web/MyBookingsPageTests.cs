using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// "My bookings" and "Reschedule" pages (T16): lists, cancel (PRG + toast, history kept), the cancellation cutoff,
/// moving a booking, and that nobody can see or change other users' bookings through them. Uses the real clock.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class MyBookingsPageTests(PostgresWebApplicationFactory factory)
{
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    /// <summary>Two days ahead on the (Stockholm) test site.</summary>
    private static readonly DateOnly Day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Stockholm).DateTime).AddDays(2);

    private static string DayText => Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Upcoming_ShowsOwnBookingsOnly_AndHistoryHasAnEmptyState()
    {
        var world = await ArrangeAsync();
        var mine = await AddBookingAsync(world.Desks[0], world.Alice);
        var bobs = await AddBookingAsync(world.Desks[1], world.Bob);
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync("/MyBookings");
        var history = await client.GetPageAsync("/MyBookings?tab=History");

        Assert.Contains($"data-booking-id=\"{mine}\" data-state=\"Upcoming\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain(bobs.ToString(), html, StringComparison.Ordinal);
        Assert.Contains("Desk D01", html, StringComparison.Ordinal);
        Assert.Contains(world.Site.Name, html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/MyBookings/Reschedule/{mine}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"cancel-modal\"", html, StringComparison.Ordinal);
        Assert.Contains("No booking history yet", history, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Upcoming_WithoutBookings_ShowsEmptyStateWithLinkToBook()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync("/MyBookings");

        Assert.Contains("No upcoming bookings", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"cancel-modal\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancel_OwnBooking_CancelsIt_AndKeepsItInTheHistory()
    {
        var world = await ArrangeAsync();
        var booking = await AddBookingAsync(world.Desks[0], world.Alice);
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync("/MyBookings");

        var post = await PostCancelAsync(client, page, booking, VersionOf(page, booking));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal("/MyBookings", post.Location);
        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains("ob-toast-success", after, StringComparison.Ordinal);
        Assert.Contains("Booking of desk D01 for", after, StringComparison.Ordinal);
        Assert.Contains("No upcoming bookings", after, StringComparison.Ordinal);

        var history = await client.GetPageAsync("/MyBookings?tab=History");
        Assert.Contains($"data-booking-id=\"{booking}\" data-state=\"Cancelled\"", history, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"cancelled-info\"", history, StringComparison.Ordinal);

        var stored = await LoadAsync(booking);
        Assert.Equal(BookingStatus.Cancelled, stored.Status);
        Assert.Equal(world.Alice.Id, stored.CancelledByUserId);
    }

    [Fact]
    public async Task Cancel_WithoutJavaScript_ShowsInlineConfirmation()
    {
        var world = await ArrangeAsync();
        var booking = await AddBookingAsync(world.Desks[0], world.Alice);
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync($"/MyBookings?cancel={booking}");

        Assert.Contains("data-testid=\"confirm-cancel-inline\"", html, StringComparison.Ordinal);
        Assert.Contains($"name=\"BookingId\" value=\"{booking}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancel_SomeoneElsesBooking_IsForbidden_AndLeavesItActive()
    {
        var world = await ArrangeAsync();
        var bobs = await AddBookingAsync(world.Desks[1], world.Bob);
        using var bob = new PageClient(factory, world.Bob.DomainUsername);
        var version = VersionOf(await bob.GetPageAsync("/MyBookings"), bobs);
        await AddBookingAsync(world.Desks[0], world.Alice); // gives Alice a cancel form (antiforgery token)
        using var alice = new PageClient(factory, world.Alice.DomainUsername);

        var post = await PostCancelAsync(alice, await alice.GetPageAsync("/MyBookings"), bobs, version); // tampered id

        var after = await alice.GetPageAsync(post.Location!);
        Assert.Contains("You can only change your own bookings.", after, StringComparison.Ordinal);
        Assert.Contains("ob-toast-danger", after, StringComparison.Ordinal);
        Assert.Equal(BookingStatus.Active, (await LoadAsync(bobs)).Status);
    }

    [Fact]
    public async Task Cancel_StaleRowVersion_IsRejected()
    {
        var world = await ArrangeAsync();
        var booking = await AddBookingAsync(world.Desks[0], world.Alice);
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync("/MyBookings");
        var version = VersionOf(page, booking);
        await TouchAsync(booking); // changed meanwhile (e.g. moved in another tab)

        var post = await PostCancelAsync(client, page, booking, version);

        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains("The booking was changed by someone else.", after, StringComparison.Ordinal);
        Assert.Equal(BookingStatus.Active, (await LoadAsync(booking)).Status);
    }

    [Fact]
    public async Task CutoffPassed_HidesTheActions_AndRejectsACancelPost()
    {
        var world = await ArrangeAsync(Open with { CancellationCutoff = TimeSpan.FromDays(5) });
        var booking = await AddBookingAsync(world.Desks[0], world.Alice);
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync("/MyBookings");

        Assert.Contains("data-testid=\"change-blocked\"", page, StringComparison.Ordinal);
        Assert.Contains("Bookings must be cancelled at least 120 h before they start.", page, StringComparison.Ordinal);
        Assert.DoesNotContain($"data-ob-cancel=\"{booking}\"", page, StringComparison.Ordinal);

        var reschedule = await client.GetPageAsync($"/MyBookings/Reschedule/{booking}");
        Assert.Contains("data-testid=\"reschedule-blocked\"", reschedule, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"booking-filter\"", reschedule, StringComparison.Ordinal);

        // A tampered post (the page has no cancel form for it; the token comes from a changeable booking further ahead).
        await AddBookingAsync(world.Desks[1], world.Alice, dayOffset: 8);
        var tokenSource = await client.GetPageAsync("/MyBookings");
        var post = await PostCancelAsync(client, tokenSource, booking, await CurrentVersionAsync(booking));
        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains("Bookings must be cancelled at least 120 h before they start.", after, StringComparison.Ordinal);
        Assert.Equal(BookingStatus.Active, (await LoadAsync(booking)).Status);
    }

    [Fact]
    public async Task Reschedule_ShowsTheFloorWithTheCurrentDeskFree_AndThePreselectedSlot()
    {
        var world = await ArrangeAsync();
        var booking = await AddBookingAsync(world.Desks[0], world.Alice, 8, 12);
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync($"/MyBookings/Reschedule/{booking}");

        Assert.Contains("data-testid=\"current-booking\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"ob-desk ob-desk-free is-current is-bookable\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"slot-Morning\" value=\"Morning\" autocomplete=\"off\" checked=\"checked\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"{DayText}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"own-booking\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reschedule_SomeoneElsesBooking_Is404()
    {
        var world = await ArrangeAsync();
        var bobs = await AddBookingAsync(world.Desks[1], world.Bob);
        using var alice = new PageClient(factory, world.Alice.DomainUsername);

        var (status, _) = await alice.GetAsync($"/MyBookings/Reschedule/{bobs}");

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Fact]
    public async Task Reschedule_CancelledBooking_SaysItCannotBeChanged()
    {
        var world = await ArrangeAsync();
        var booking = await AddBookingAsync(world.Desks[0], world.Alice);
        await CancelInDbAsync(booking, world.Alice.Id);
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync($"/MyBookings/Reschedule/{booking}");

        Assert.Contains("This booking is no longer active.", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Move_ToAnotherDeskAndSlot_ReschedulesTheSameBooking()
    {
        var world = await ArrangeAsync();
        var booking = await AddBookingAsync(world.Desks[0], world.Alice);
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync($"/MyBookings/Reschedule/{booking}?floor={world.FloorId}&date={DayText}&slot=Afternoon");

        var post = await PostMoveAsync(client, page, booking, world, world.Desks[2].Id, "Afternoon");

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal("/MyBookings", post.Location);
        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains("Booking moved to desk D03", after, StringComparison.Ordinal);

        var stored = await LoadAsync(booking);
        Assert.Equal(BookingStatus.Active, stored.Status);
        Assert.Equal(world.Desks[2].Id, stored.DeskId);
        Assert.Equal(LocalToUtc(12), stored.StartUtc);
        Assert.Equal(LocalToUtc(17), stored.EndUtc);
    }

    [Fact]
    public async Task Move_ToADeskBookedByOthers_ShowsDeskAlreadyBooked_AndKeepsTheBooking()
    {
        var world = await ArrangeAsync();
        var booking = await AddBookingAsync(world.Desks[0], world.Alice);
        await AddBookingAsync(world.Desks[1], world.Bob);
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync($"/MyBookings/Reschedule/{booking}");
        Assert.Contains("data-desk-code=\"D02\" data-status=\"booked\"", page, StringComparison.Ordinal);

        var post = await PostMoveAsync(client, page, booking, world, world.Desks[1].Id, "FullDay");

        Assert.StartsWith($"/MyBookings/Reschedule/{booking}?floor=", post.Location, StringComparison.Ordinal);
        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains(BookingResult.DeskAlreadyBooked, after, StringComparison.Ordinal);
        Assert.Contains("ob-toast-warning", after, StringComparison.Ordinal);
        Assert.Equal(world.Desks[0].Id, (await LoadAsync(booking)).DeskId);
    }

    [Fact]
    public async Task Move_SomeoneElsesBooking_IsForbidden()
    {
        var world = await ArrangeAsync();
        var bobs = await AddBookingAsync(world.Desks[1], world.Bob);
        var aliceOwn = await AddBookingAsync(world.Desks[0], world.Alice);
        using var alice = new PageClient(factory, world.Alice.DomainUsername);
        var page = await alice.GetPageAsync($"/MyBookings/Reschedule/{aliceOwn}"); // for the antiforgery token

        var post = await alice.PostAsync($"/MyBookings/Reschedule/{bobs}?handler=Move", page,
            ("DeskId", world.Desks[2].Id.ToString()), ("FloorId", world.FloorId.ToString()), ("Date", DayText), ("Slot", "FullDay"),
            ("RowVersion", await CurrentVersionAsync(bobs)));

        Assert.Equal("/MyBookings", post.Location);
        var after = await alice.GetPageAsync(post.Location!);
        Assert.Contains("You can only change your own bookings.", after, StringComparison.Ordinal);
        Assert.Equal(world.Desks[1].Id, (await LoadAsync(bobs)).DeskId);
    }

    [Fact]
    public async Task CancelSelected_Confirmed_CancelsThePickedBookingsOnly()
    {
        var world = await ArrangeAsync();
        var first = await AddBookingAsync(world.Desks[0], world.Alice);
        var second = await AddBookingAsync(world.Desks[0], world.Alice, dayOffset: 1);
        var kept = await AddBookingAsync(world.Desks[0], world.Alice, dayOffset: 2);
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync("/MyBookings");
        Assert.Contains("data-testid=\"bulk-cancel\"", page, StringComparison.Ordinal);
        Assert.Contains($"name=\"Selected\" value=\"{kept}\" form=\"bulk-cancel\"", page, StringComparison.Ordinal);

        var post = await client.PostAsync("/MyBookings?handler=CancelSelected", page,
            ("Selected", first.ToString()), ("Selected", second.ToString()),
            ($"RowVersions[{first}]", VersionOf(page, first)), ($"RowVersions[{second}]", VersionOf(page, second)),
            ($"RowVersions[{kept}]", VersionOf(page, kept)), ("Confirmed", "true"), ("Tab", "Upcoming"), ("ListPage", "1"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal(BookingStatus.Cancelled, (await LoadAsync(first)).Status);
        Assert.Equal(BookingStatus.Cancelled, (await LoadAsync(second)).Status);
        Assert.Equal(BookingStatus.Active, (await LoadAsync(kept)).Status);
        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains("ob-toast-success", after, StringComparison.Ordinal);
        Assert.Contains("Cancelled 2 bookings: desk D01", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelSelected_WithoutConfirmation_ShowsTheInlineConfirmation_AndCancelsNothing()
    {
        var world = await ArrangeAsync();
        var first = await AddBookingAsync(world.Desks[0], world.Alice);
        var second = await AddBookingAsync(world.Desks[1], world.Alice, dayOffset: 1);
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync("/MyBookings");

        var post = await client.PostAsync("/MyBookings?handler=CancelSelected", page,
            ("Selected", first.ToString()), ("Selected", second.ToString()),
            ($"RowVersions[{first}]", VersionOf(page, first)), ($"RowVersions[{second}]", VersionOf(page, second)),
            ("Tab", "Upcoming"), ("ListPage", "1"));

        Assert.Equal(HttpStatusCode.OK, post.Status);
        Assert.Contains("data-testid=\"confirm-cancel-selected\"", post.Html, StringComparison.Ordinal);
        Assert.Contains("Cancel 2 bookings?", post.Html, StringComparison.Ordinal);
        Assert.Equal(BookingStatus.Active, (await LoadAsync(first)).Status);
        Assert.Equal(BookingStatus.Active, (await LoadAsync(second)).Status);
    }

    [Fact]
    public async Task CancelSelected_WithSomeoneElsesBooking_CancelsOnlyOwn_AndReportsTheRest()
    {
        var world = await ArrangeAsync();
        var mine = await AddBookingAsync(world.Desks[0], world.Alice);
        var other = await AddBookingAsync(world.Desks[0], world.Alice, dayOffset: 1);
        var bobs = await AddBookingAsync(world.Desks[1], world.Bob);
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync("/MyBookings");

        var post = await client.PostAsync("/MyBookings?handler=CancelSelected", page,
            ("Selected", mine.ToString()), ("Selected", bobs.ToString()), // tampered: Bob's booking id
            ($"RowVersions[{mine}]", VersionOf(page, mine)), ($"RowVersions[{other}]", VersionOf(page, other)),
            ($"RowVersions[{bobs}]", await CurrentVersionAsync(bobs)), ("Confirmed", "true"), ("Tab", "Upcoming"), ("ListPage", "1"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal(BookingStatus.Cancelled, (await LoadAsync(mine)).Status);
        Assert.Equal(BookingStatus.Active, (await LoadAsync(bobs)).Status);
        var after = await client.GetPageAsync(post.Location!);
        Assert.Contains("ob-toast-warning", after, StringComparison.Ordinal);
        Assert.Contains("Not cancelled: You can only change your own bookings. (a booking)", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelSelected_StaleRowVersion_KeepsThatBooking()
    {
        var world = await ArrangeAsync();
        var first = await AddBookingAsync(world.Desks[0], world.Alice);
        var second = await AddBookingAsync(world.Desks[0], world.Alice, dayOffset: 1);
        using var client = new PageClient(factory, world.Alice.DomainUsername);
        var page = await client.GetPageAsync("/MyBookings");
        await TouchAsync(second);

        var post = await client.PostAsync("/MyBookings?handler=CancelSelected", page,
            ("Selected", first.ToString()), ("Selected", second.ToString()),
            ($"RowVersions[{first}]", VersionOf(page, first)), ($"RowVersions[{second}]", VersionOf(page, second)),
            ("Confirmed", "true"), ("Tab", "Upcoming"), ("ListPage", "1"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal(BookingStatus.Cancelled, (await LoadAsync(first)).Status);
        Assert.Equal(BookingStatus.Active, (await LoadAsync(second)).Status);
    }

    [Fact]
    public async Task Selection_IsOfferedOnlyWithTwoOrMoreChangeableBookings()
    {
        var world = await ArrangeAsync();
        await AddBookingAsync(world.Desks[0], world.Alice);
        using var client = new PageClient(factory, world.Alice.DomainUsername);

        var html = await client.GetPageAsync("/MyBookings");

        Assert.DoesNotContain("data-testid=\"bulk-cancel\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-ob-select", html, StringComparison.Ordinal);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Guid FloorId, List<Desk> Desks, User Alice, User Bob);

    private async Task<World> ArrangeAsync(BookingPolicySettings? policy = null)
    {
        await using var arrange = Arrange(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 3);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, policy ?? Open));
        var world = new World(site, area.FloorId, desks, TestData.AddUser(db), TestData.AddUser(db));
        await db.SaveChangesAsync();
        return world;
    }

    private static DateTimeOffset LocalToUtc(int hour) =>
        new(TimeZoneInfo.ConvertTimeToUtc(Day.ToDateTime(new TimeOnly(hour, 0)), Stockholm), TimeSpan.Zero);

    /// <summary>Active booking on <see cref="Day"/> from/to the given Stockholm hours.</summary>
    private async Task<Guid> AddBookingAsync(Desk desk, User user, int fromHour = 8, int toHour = 17, int dayOffset = 0)
    {
        await using var arrange = Arrange(out var db);
        var booking = Booking.Create(
            desk.Id, user.Id, LocalToUtc(fromHour).AddDays(dayOffset), LocalToUtc(toHour).AddDays(dayOffset), DateTimeOffset.UtcNow);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking.Id;
    }

    private async Task CancelInDbAsync(Guid bookingId, Guid byUserId)
    {
        await using var arrange = Arrange(out var db);
        (await db.Bookings.SingleAsync(b => b.Id == bookingId)).Cancel(byUserId, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
    }

    /// <summary>Changes the row (same values) so its row version moves on.</summary>
    private async Task TouchAsync(Guid bookingId)
    {
        await using var arrange = Arrange(out var db);
        var booking = await db.Bookings.SingleAsync(b => b.Id == bookingId);
        booking.SetExternalCalendarEventId("touched");
        await db.SaveChangesAsync();
    }

    private async Task<Booking> LoadAsync(Guid bookingId)
    {
        await using var arrange = Arrange(out var db);
        return await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == bookingId);
    }

    private async Task<string> CurrentVersionAsync(Guid bookingId)
    {
        await using var arrange = Arrange(out var db);
        var booking = await db.Bookings.SingleAsync(b => b.Id == bookingId);
        return Application.Common.Persistence.RowVersions.Get(db.Bookings.Entry(booking));
    }

    private static string VersionOf(string html, Guid bookingId)
    {
        var match = Regex.Match(html, $"data-ob-cancel=\"{bookingId}\" data-ob-version=\"(?<v>[^\"]+)\"");
        Assert.True(match.Success, "cancel link with row version missing");
        return match.Groups["v"].Value;
    }

    private static Task<PostResult> PostCancelAsync(PageClient client, string page, Guid bookingId, string rowVersion) =>
        client.PostAsync("/MyBookings?handler=Cancel", page,
            ("BookingId", bookingId.ToString()), ("RowVersion", rowVersion), ("Tab", "Upcoming"), ("ListPage", "1"));

    private static Task<PostResult> PostMoveAsync(PageClient client, string page, Guid bookingId, World world, Guid deskId, string slot) =>
        client.PostAsync($"/MyBookings/Reschedule/{bookingId}?handler=Move", page,
            ("DeskId", deskId.ToString()), ("FloorId", world.FloorId.ToString()), ("Date", DayText), ("Slot", slot),
            ("RowVersion", PageClient.RowVersionIn(page)));

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
