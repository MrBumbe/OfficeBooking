using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Bookings;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Holidays;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Holidays;

/// <summary>
/// Bookings on days that became a holiday later (T34, ADR-063) against real PostgreSQL: the booking stores whether its
/// holiday was confirmed, unconfirmed ones are listed for the site's administrators (allowed + forbidden), the site
/// bookings list filters and marks them, and a manager keeps one (allowed + forbidden, audited).
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class HolidayBookingFlagTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 4 October 2027, 08:00 in Stockholm (CEST).</summary>
    private static readonly DateTimeOffset Now = new(2027, 10, 4, 6, 0, 0, TimeSpan.Zero);

    /// <summary>Wednesday 6 October 2027 – a holiday of the site's calendar from the start.</summary>
    private static readonly DateOnly Holiday = new(2027, 10, 6);

    /// <summary>Tuesday 5 October 2027 – an ordinary day until the test adds a closure day.</summary>
    private static readonly DateOnly Tuesday = new(2027, 10, 5);

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: false, CancellationCutoff: null);

    private readonly FakeClock _clock = new(Now);

    [Fact]
    public async Task TheBooking_RemembersWhetherItsHolidayWasConfirmed_WhenMadeAndMoved()
    {
        var world = await ArrangeAsync();
        await using var actor = Act(world.User);

        var onHoliday = (await actor.Service.CreateAsync(
            new CreateBookingInput(world.Desks[0].Id, new BookingRequest(BookingSlot.FullDay, Holiday), ConfirmHoliday: true))).Booking!;
        var ordinary = (await actor.Service.CreateAsync(
            new CreateBookingInput(world.Desks[1].Id, new BookingRequest(BookingSlot.FullDay, Tuesday), ConfirmHoliday: true))).Booking!;
        Assert.True(await ConfirmedAsync(onHoliday.Id));
        Assert.False(await ConfirmedAsync(ordinary.Id)); // the tick only counts on a holiday

        // Same day, another desk: kept. Another (ordinary) day: cleared. Back onto the holiday: confirmed again.
        Assert.True((await actor.Service.RescheduleAsync(onHoliday.Id, new RescheduleBookingInput(world.Desks[1].Id, new BookingRequest(BookingSlot.FullDay, Holiday)))).Succeeded);
        Assert.True(await ConfirmedAsync(onHoliday.Id));
        Assert.True((await actor.Service.RescheduleAsync(onHoliday.Id, new RescheduleBookingInput(world.Desks[1].Id, new BookingRequest(BookingSlot.FullDay, new DateOnly(2027, 10, 8))))).Succeeded);
        Assert.False(await ConfirmedAsync(onHoliday.Id));
        Assert.True((await actor.Service.RescheduleAsync(
            onHoliday.Id, new RescheduleBookingInput(world.Desks[1].Id, new BookingRequest(BookingSlot.FullDay, Holiday), ConfirmHoliday: true))).Succeeded);
        Assert.True(await ConfirmedAsync(onHoliday.Id));
    }

    [Fact]
    public async Task ADayThatBecomesAClosureDay_FlagsItsUnconfirmedBookings_ForTheSiteAdmin()
    {
        var world = await ArrangeAsync();
        await using (var user = Act(world.User))
        {
            await BookAsync(user, world.Desks[0], Tuesday);
            var cancelled = await BookAsync(user, world.Desks[0], new DateOnly(2027, 10, 8));
            Assert.True((await user.Service.CancelAsync(cancelled)).Succeeded);
            await BookAsync(user, world.Desks[0], Holiday, confirm: true); // confirmed – not flagged
        }

        await using (var colleague = Act(world.Colleague))
        {
            await BookAsync(colleague, world.Desks[1], Tuesday);
        }

        await using var admin = Act(world.User, BookingActor.AdminOf(world.Site.Id));
        var flags = admin.Create<HolidayBookingFlags>();
        Assert.Empty(await flags.GetAsync(world.Site.Id));

        var siteHolidays = admin.Create<SiteHolidayAdminService>();
        Assert.True((await siteHolidays.AddClosureDayAsync(world.Site.Id, Tuesday, "Office move")).Succeeded);
        Assert.True((await siteHolidays.AddClosureDayAsync(world.Site.Id, new DateOnly(2027, 10, 8), "Bridge day")).Succeeded);

        var flag = Assert.Single(await flags.GetAsync(world.Site.Id));
        Assert.Equal(new HolidayBookingFlag(world.Site.Id, world.Site.Name, Tuesday, "Office move", 2), flag);
        Assert.Equal([flag], await flags.GetAsync());
        Assert.Equal([flag], await flags.GetAsync(calendarId: world.CalendarId));
        Assert.Empty(await flags.GetAsync(calendarId: Guid.NewGuid()));

        // Once the day has passed it is no longer listed.
        _clock.UtcNow = new DateTimeOffset(2027, 10, 6, 6, 0, 0, TimeSpan.Zero);
        Assert.Empty(await flags.GetAsync(world.Site.Id));
    }

    [Fact]
    public async Task Flags_AreForSiteAdminsAndGlobalAdminsOnly()
    {
        var world = await ArrangeAsync();
        await using (var user = Act(world.User))
        {
            await BookAsync(user, world.Desks[0], Tuesday);
        }

        await AddClosureDayAsync(world.Site.Id, Tuesday);

        foreach (var roles in new[] { BookingActor.AdminOf(world.OtherSite.Id), BookingActor.ManagerOf(world.Site.Id), [] })
        {
            await using var actor = Act(world.User, roles);
            Assert.Empty(await actor.Create<HolidayBookingFlags>().GetAsync());
            Assert.Empty(await actor.Create<HolidayBookingFlags>().GetAsync(world.Site.Id));
        }

        await using var global = Act(world.User, BookingActor.GlobalAdmin());
        Assert.Contains(await global.Create<HolidayBookingFlags>().GetAsync(), f => f.SiteId == world.Site.Id && f.Count == 1);
    }

    [Fact]
    public async Task SiteBookingsList_MarksHolidayBookings_AndFiltersTheUnconfirmedOnes()
    {
        var world = await ArrangeAsync();
        Guid unconfirmed, confirmed;
        await using (var user = Act(world.User))
        {
            unconfirmed = await BookAsync(user, world.Desks[0], Tuesday);
            confirmed = await BookAsync(user, world.Desks[0], Holiday, confirm: true);
            await BookAsync(user, world.Desks[1], new DateOnly(2027, 10, 8));
        }

        await AddClosureDayAsync(world.Site.Id, Tuesday);

        await using var manager = Act(world.User, BookingActor.ManagerOf(world.Site.Id));
        var queries = manager.Resolve<ISiteBookingsQueries>();
        var all = (await queries.GetBookingsAsync(new SiteBookingsFilter(world.Site.Id, Tuesday, new DateOnly(2027, 10, 8)))).Value!;
        Assert.Equal(3, all.TotalCount);
        Assert.False(all.HolidayOnly);
        var tuesday = Assert.Single(all.Items, i => i.Id == unconfirmed);
        Assert.Equal(("Office move", true), (tuesday.HolidayName, tuesday.HolidayUnconfirmed));
        var holiday = Assert.Single(all.Items, i => i.Id == confirmed);
        Assert.Equal(("Test Day", false), (holiday.HolidayName, holiday.HolidayUnconfirmed));
        Assert.Single(all.Items, i => i.HolidayName is null);

        var only = (await queries.GetBookingsAsync(
            new SiteBookingsFilter(world.Site.Id, Tuesday, new DateOnly(2027, 10, 8), HolidayOnly: true))).Value!;
        Assert.True(only.HolidayOnly);
        Assert.Equal(unconfirmed, Assert.Single(only.Items).Id);
    }

    [Fact]
    public async Task AManager_KeepsAFlaggedBooking_Audited_TheOwnerAndOtherSitesCannot()
    {
        var world = await ArrangeAsync();
        Guid bookingId;
        await using (var user = Act(world.User))
        {
            bookingId = await BookAsync(user, world.Desks[0], Tuesday);
        }

        await AddClosureDayAsync(world.Site.Id, Tuesday);
        var rowVersion = await RowVersionAsync(bookingId);

        foreach (var roles in new[] { BookingActor.AdminOf(world.OtherSite.Id), [] })
        {
            await using var denied = Act(world.User, roles);
            Assert.Equal(AdminOutcome.Forbidden, (await denied.Create<HolidayBookingFlags>().KeepAsync(bookingId, rowVersion)).Outcome);
        }

        await using (var stale = Act(world.User, BookingActor.ManagerOf(world.Site.Id)))
        {
            Assert.Equal(AdminOutcome.NotFound, (await stale.Create<HolidayBookingFlags>().KeepAsync(Guid.NewGuid(), rowVersion)).Outcome);
            Assert.Equal(AdminOutcome.Conflict, (await stale.Create<HolidayBookingFlags>().KeepAsync(bookingId, "1")).Outcome);
        }

        await using var manager = Act(world.User, BookingActor.ManagerOf(world.Site.Id));
        var flags = manager.Create<HolidayBookingFlags>();
        Assert.True((await flags.KeepAsync(bookingId, rowVersion)).Succeeded);
        Assert.True(await ConfirmedAsync(bookingId));

        await using (var admin = Act(world.User, BookingActor.AdminOf(world.Site.Id)))
        {
            Assert.Empty(await admin.Create<HolidayBookingFlags>().GetAsync(world.Site.Id));
        }

        await using var _ = Arrange(out var db);
        Assert.True(await db.AuditEntries.AnyAsync(a => a.EntityType == nameof(Booking) && a.EntityId == bookingId.ToString()
                                                         && a.CorrelationId == manager.CorrelationId));
    }

    [Fact]
    public async Task Keep_IsRefused_OnAnOrdinaryDay_AndForACancelledBooking()
    {
        var world = await ArrangeAsync();
        Guid ordinary, cancelled;
        await using (var user = Act(world.User))
        {
            ordinary = await BookAsync(user, world.Desks[0], new DateOnly(2027, 10, 8));
            cancelled = await BookAsync(user, world.Desks[0], Holiday, confirm: true);
            Assert.True((await user.Service.CancelAsync(cancelled)).Succeeded);
        }

        await using var global = Act(world.User, BookingActor.GlobalAdmin());
        var flags = global.Create<HolidayBookingFlags>();
        Assert.Equal(AdminOutcome.Invalid, (await flags.KeepAsync(ordinary, await RowVersionAsync(ordinary))).Outcome);
        Assert.Equal(AdminOutcome.Invalid, (await flags.KeepAsync(cancelled, await RowVersionAsync(cancelled))).Outcome);
        Assert.False(await ConfirmedAsync(ordinary));
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Site OtherSite, List<Desk> Desks, User User, User Colleague, Guid CalendarId);

    /// <summary>A site with an open weekday policy, linked to a calendar with "Test Day" (Wed 6 Oct 2027).</summary>
    private async Task<World> ArrangeAsync()
    {
        await using var _ = Arrange(out var db);
        var (site, _, desks) = TestData.AddSiteWithDesks(db, 2);
        var (otherSite, _, _) = TestData.AddSiteWithDesks(db, 1);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var calendar = HolidayCalendar.Create("Flag calendar " + TestData.UniqueSuffix(), null);
        db.HolidayCalendars.Add(calendar);
        db.Holidays.Add(Domain.Holidays.Holiday.Create(calendar.Id, Holiday, "Test Day"));
        site.SetHolidayCalendar(calendar.Id);
        var user = TestData.AddUser(db);
        var colleague = TestData.AddUser(db);
        await db.SaveChangesAsync();
        return new World(site, otherSite, desks, user, colleague, calendar.Id);
    }

    private static async Task<Guid> BookAsync(BookingActor actor, Desk desk, DateOnly date, bool confirm = false)
    {
        var result = await actor.Service.CreateAsync(
            new CreateBookingInput(desk.Id, new BookingRequest(BookingSlot.FullDay, date), ConfirmHoliday: confirm));
        Assert.True(result.Succeeded, result.Message);
        return result.Booking!.Id;
    }

    private async Task AddClosureDayAsync(Guid siteId, DateOnly date)
    {
        await using var _ = Arrange(out var db);
        db.SiteClosureDays.Add(SiteClosureDay.Create(siteId, date, "Office move"));
        await db.SaveChangesAsync();
    }

    private async Task<bool> ConfirmedAsync(Guid bookingId)
    {
        await using var _ = Arrange(out var db);
        return await db.Bookings.Where(b => b.Id == bookingId).Select(b => b.HolidayConfirmed).SingleAsync();
    }

    private async Task<string> RowVersionAsync(Guid bookingId)
    {
        await using var _ = Arrange(out var db);
        var booking = await db.Bookings.SingleAsync(b => b.Id == bookingId);
        return Application.Common.Persistence.RowVersions.Get(db.Entry(booking));
    }

    private BookingActor Act(User user, params System.Security.Claims.Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);

    private AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
