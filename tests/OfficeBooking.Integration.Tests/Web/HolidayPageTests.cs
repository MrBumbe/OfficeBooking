using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Holidays;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Public holiday pages (T33, ADR-063): the calendar pages are Global Admin only, a site's Holidays page is for its Site
/// Admins (allowed + forbidden), the booking page warns and needs the confirmation, and the Administration page reminds
/// Global Admins of missing years.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class HolidayPageTests(PostgresWebApplicationFactory factory)
{
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    /// <summary>Two days ahead on the (Stockholm) test site – the test holiday.</summary>
    private static readonly DateOnly Day = DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm")).DateTime).AddDays(2);

    private static string DayText => Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task CalendarPages_AllowedForGlobalAdmins_ForbiddenForSiteAdminsAndUsers()
    {
        var world = await ArrangeAsync();
        using var global = new PageClient(factory, GlobalAdmin);
        using var siteAdmin = new PageClient(factory, world.Admin.DomainUsername);
        using var user = new PageClient(factory, world.User.DomainUsername);

        Assert.Contains($"data-calendar-name=\"{world.CalendarName}\"", await global.GetPageAsync("/Admin/Holidays"), StringComparison.Ordinal);
        Assert.Contains("Holiday Day", await global.GetPageAsync($"/Admin/Holidays/Calendar/{world.CalendarId}?year={Day.Year}"), StringComparison.Ordinal);

        foreach (var client in new[] { siteAdmin, user })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Admin/Holidays")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Holidays/Calendar/{world.CalendarId}")).Status);
        }

        // The admin menu offers the section to Global Admins only.
        Assert.Contains("/Admin/Holidays", await global.GetPageAsync("/Admin"), StringComparison.Ordinal);
        Assert.DoesNotContain("/Admin/Holidays", await siteAdmin.GetPageAsync("/Admin"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GlobalAdmin_CreatesGeneratesAndImports_ThroughThePages_SiteAdminPostIsForbidden()
    {
        var world = await ArrangeAsync();
        using var global = new PageClient(factory, GlobalAdmin);
        using var siteAdmin = new PageClient(factory, world.Admin.DomainUsername);
        var list = await global.GetPageAsync("/Admin/Holidays");
        var name = "Saxony " + TestData.UniqueSuffix();

        var forbidden = await siteAdmin.PostAsync("/Admin/Holidays", await siteAdmin.GetPageAsync("/Profile"), ("Input.Name", name), ("Input.RuleSet", "DE-SN"));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.Status);

        var created = await global.PostAsync("/Admin/Holidays", list, ("Input.Name", name), ("Input.RuleSet", "DE-SN"));
        Assert.Equal(HttpStatusCode.Redirect, created.Status);
        var id = await QueryAsync(db => db.HolidayCalendars.Where(c => c.Name == name).Select(c => c.Id).SingleAsync());
        Assert.StartsWith($"/Admin/Holidays/Calendar/{id}", created.Location, StringComparison.Ordinal);

        var page = await global.GetPageAsync(created.Location!);
        var generated = await global.PostAsync($"/Admin/Holidays/Calendar/{id}?handler=Generate", page, ("generateYear", "2035"));
        Assert.Equal(HttpStatusCode.Redirect, generated.Status);
        Assert.Contains("added for 2035", await global.GetPageAsync(generated.Location!), StringComparison.Ordinal);
        Assert.Equal(11, await QueryAsync(db => db.Holidays.CountAsync(h => h.CalendarId == id && h.Date.Year == 2035)));

        var csv = Encoding.UTF8.GetBytes("2036-01-01,New Year's Day\n2036-12-24,Christmas Eve\n");
        var imported = await global.PostFileAsync($"/Admin/Holidays/Calendar/{id}?handler=Import&year=2036", page, "file", "holidays.csv", csv, "text/csv");
        Assert.Equal(HttpStatusCode.Redirect, imported.Status);
        Assert.Equal(2, await QueryAsync(db => db.Holidays.CountAsync(h => h.CalendarId == id && h.Date.Year == 2036)));
    }

    [Fact]
    public async Task SiteHolidaysPage_AllowedForTheSitesAdmins_ForbiddenForOthers()
    {
        var world = await ArrangeAsync();
        using var admin = new PageClient(factory, world.Admin.DomainUsername);
        using var foreign = new PageClient(factory, world.ForeignAdmin.DomainUsername);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);
        using var user = new PageClient(factory, world.User.DomainUsername);
        var url = $"/Admin/Sites/{world.Site.Id}/Holidays?year={Day.Year}";

        var page = await admin.GetPageAsync(url);
        Assert.Contains("Holiday Day", page, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"site-holidays-link\"", await admin.GetPageAsync($"/Admin/Sites/Details/{world.Site.Id}"), StringComparison.Ordinal);
        foreach (var client in new[] { foreign, manager, user })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).Status);
        }

        var closure = await admin.PostAsync($"/Admin/Sites/{world.Site.Id}/Holidays?handler=AddClosure&year={Day.Year}", page,
            ("date", Day.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("name", "Bridge day"));
        Assert.Equal(HttpStatusCode.Redirect, closure.Status);
        Assert.True(await QueryAsync(db => db.SiteClosureDays.AnyAsync(c => c.SiteId == world.Site.Id && c.Name == "Bridge day")));

        var byForeign = await foreign.PostAsync($"/Admin/Sites/{world.Site.Id}/Holidays?handler=Calendar", await foreign.GetPageAsync("/Profile"), ("calendarId", ""));
        Assert.Equal(HttpStatusCode.Forbidden, byForeign.Status);
        Assert.NotNull(await QueryAsync(db => db.Sites.Where(s => s.Id == world.Site.Id).Select(s => s.HolidayCalendarId).SingleAsync()));
    }

    [Fact]
    public async Task BookingPage_WarnsOnAHoliday_AndBooksOnlyWithTheConfirmation()
    {
        var world = await ArrangeAsync();
        using var client = new PageClient(factory, world.User.DomainUsername);
        var grid = $"/?floor={world.FloorId}&date={DayText}&slot=FullDay";

        var page = await client.GetPageAsync(grid);
        Assert.Contains("data-testid=\"holiday-info\"", page, StringComparison.Ordinal);
        Assert.Contains("is Holiday Day</strong>", page, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"holiday-confirm\"", page, StringComparison.Ordinal);
        Assert.Contains("ob-holiday-day", page, StringComparison.Ordinal);

        var days = await client.GetPageAsync($"/?handler=DeskDays&desk={world.Desks[0].Id}&date={DayText}&slot=FullDay");
        Assert.Contains("\"kind\":\"holiday\"", days, StringComparison.Ordinal);
        Assert.Contains("\"holiday\":\"Holiday Day\"", days, StringComparison.Ordinal);

        var unconfirmed = await client.PostAsync("/?handler=Book", page,
            ("DeskId", world.Desks[0].Id.ToString()), ("FloorId", world.FloorId.ToString()), ("Date", DayText), ("Slot", "FullDay"));
        Assert.Equal(HttpStatusCode.Redirect, unconfirmed.Status);
        var after = await client.GetPageAsync(unconfirmed.Location!);
        Assert.Contains("ob-toast-warning", after, StringComparison.Ordinal);
        Assert.Contains("the office is normally closed", after, StringComparison.Ordinal);
        Assert.False(await QueryAsync(db => db.Bookings.AnyAsync(b => b.DeskId == world.Desks[0].Id)));

        var confirmed = await client.PostAsync("/?handler=Book", page,
            ("DeskId", world.Desks[0].Id.ToString()), ("FloorId", world.FloorId.ToString()), ("Date", DayText), ("Slot", "FullDay"),
            ("ConfirmHoliday", "true"));
        Assert.Equal(HttpStatusCode.Redirect, confirmed.Status);
        Assert.True(await QueryAsync(db => db.Bookings.AnyAsync(b => b.DeskId == world.Desks[0].Id && b.Status == BookingStatus.Active)));
    }

    [Fact]
    public async Task AdministrationPage_RemindsGlobalAdminsOfMissingYears()
    {
        var world = await ArrangeAsync(emptyCalendar: true);
        using var global = new PageClient(factory, GlobalAdmin);
        using var siteAdmin = new PageClient(factory, world.Admin.DomainUsername);

        var html = await global.GetPageAsync("/Admin");
        Assert.Contains("data-testid=\"missing-holidays\"", html, StringComparison.Ordinal);
        Assert.Contains(world.CalendarName, html, StringComparison.Ordinal);
        Assert.DoesNotContain(world.CalendarName, await siteAdmin.GetPageAsync("/Admin"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnconfirmedHolidayBookings_AreShownToTheSitesAdmins_AndAManagerKeepsOne()
    {
        var world = await ArrangeAsync();
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
        var start = new DateTimeOffset(Day.ToDateTime(new TimeOnly(8, 0)), zone.GetUtcOffset(Day.ToDateTime(new TimeOnly(8, 0))));
        Guid bookingId;
        string rowVersion;
        {
            // Made before the day became a holiday: never confirmed.
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            var booking = Booking.Create(world.Desks[0].Id, world.User.Id, start, start.AddHours(9), DateTimeOffset.UtcNow);
            db.Bookings.Add(booking);
            await db.SaveChangesAsync();
            (bookingId, rowVersion) = (booking.Id, OfficeBooking.Application.Common.Persistence.RowVersions.Get(db.Entry(booking)));
        }

        using var admin = new PageClient(factory, world.Admin.DomainUsername);
        using var foreign = new PageClient(factory, world.ForeignAdmin.DomainUsername);
        using var manager = new PageClient(factory, world.Manager.DomainUsername);

        var start1 = await admin.GetPageAsync("/Admin");
        Assert.Contains("data-testid=\"holiday-bookings\"", start1, StringComparison.Ordinal);
        Assert.Contains($"data-date=\"{DayText}\"", start1, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"holiday-bookings\"", await admin.GetPageAsync($"/Admin/Sites/{world.Site.Id}/Holidays"), StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"holiday-bookings\"", await manager.GetPageAsync("/Admin"), StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"holiday-bookings\"", await foreign.GetPageAsync("/Admin"), StringComparison.Ordinal);

        var listUrl = $"/Admin/Bookings?site={world.Site.Id}&from={DayText}&to={DayText}&holiday=true";
        var list = await manager.GetPageAsync(listUrl);
        Assert.Contains("data-testid=\"site-booking-holiday-unconfirmed\"", list, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"site-booking-keep\"", list, StringComparison.Ordinal);

        var byForeign = await foreign.PostAsync($"/Admin/Bookings?handler=Keep&site={world.Site.Id}", await foreign.GetPageAsync("/Profile"),
            ("bookingId", bookingId.ToString()), ("rowVersion", rowVersion));
        Assert.Equal(HttpStatusCode.Forbidden, byForeign.Status);

        var kept = await manager.PostAsync($"/Admin/Bookings?handler=Keep&site={world.Site.Id}&holiday=true", list,
            ("bookingId", bookingId.ToString()), ("rowVersion", rowVersion));
        Assert.Equal(HttpStatusCode.Redirect, kept.Status);
        Assert.Contains("holiday=true", kept.Location, StringComparison.Ordinal);
        Assert.True(await QueryAsync(db => db.Bookings.Where(b => b.Id == bookingId).Select(b => b.HolidayConfirmed).SingleAsync()));
        Assert.DoesNotContain("data-testid=\"holiday-bookings\"", await admin.GetPageAsync("/Admin"), StringComparison.Ordinal);
        Assert.Contains("data-testid=\"site-bookings-empty\"", await manager.GetPageAsync(listUrl), StringComparison.Ordinal);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private sealed record World(
        Site Site, Guid FloorId, List<Desk> Desks, User User, User Admin, User ForeignAdmin, User Manager, Guid CalendarId, string CalendarName);

    /// <summary>A site linked to a calendar with "Holiday Day" on <see cref="Day"/> (none with <paramref name="emptyCalendar"/>).</summary>
    private async Task<World> ArrangeAsync(bool emptyCalendar = false)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 2);
        var (otherSite, _, _) = TestData.AddSiteWithDesks(db, 1);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var calendar = HolidayCalendar.Create("Page calendar " + TestData.UniqueSuffix(), null);
        db.HolidayCalendars.Add(calendar);
        if (!emptyCalendar)
        {
            db.Holidays.Add(Domain.Holidays.Holiday.Create(calendar.Id, Day, "Holiday Day"));
        }

        site.SetHolidayCalendar(calendar.Id);
        var (user, admin, foreign, manager) = (TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db), TestData.AddUser(db));
        db.UserRoleAssignments.AddRange(
            UserRoleAssignment.GrantSiteAdmin(admin.Id, site.Id),
            UserRoleAssignment.GrantSiteAdmin(foreign.Id, otherSite.Id),
            UserRoleAssignment.GrantSiteManager(manager.Id, site.Id));
        await db.SaveChangesAsync();
        return new World(site, area.FloorId, desks, user, admin, foreign, manager, calendar.Id, calendar.Name);
    }

    private async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await query(db);
    }
}
