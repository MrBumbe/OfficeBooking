using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Attendance;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Domain.Holidays;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Reports;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Holidays;

/// <summary>
/// Public holidays (T33, ADR-063) against real PostgreSQL: calendars are Global Admin only, a site's calendar link,
/// switched-off holidays and closure days are Site Admin of the site (allowed + forbidden for both roles), booking a
/// holiday needs a confirmation (create and move), the picker and grid name the holiday, attendance counts it as closed,
/// and the reminder e-mail for missing years.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class HolidayTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 4 October 2027, 08:00 in Stockholm (CEST) – after 1 October, so next year is expected too.</summary>
    private static readonly DateTimeOffset Now = new(2027, 10, 4, 6, 0, 0, TimeSpan.Zero);

    /// <summary>Wednesday 6 October 2027 – the test holiday.</summary>
    private static readonly DateOnly Holiday = new(2027, 10, 6);

    private static readonly DateOnly Tuesday = new(2027, 10, 5);

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: false, CancellationCutoff: null);

    private readonly FakeClock _clock = new(Now);

    // ---- calendars (Global Admin) --------------------------------------------------------------------------------

    [Fact]
    public async Task GlobalAdmin_CreatesACalendarFromRules_WithThisAndNextYear_Audited()
    {
        var world = await ArrangeAsync();
        await using var actor = Act(world.User, BookingActor.GlobalAdmin());
        var service = actor.Create<HolidayCalendarAdminService>();

        var created = await service.CreateAsync("Sweden " + TestData.UniqueSuffix(), "se");

        Assert.True(created.Succeeded);
        await using var _ = Arrange(out var db);
        var entries = await db.Holidays.Where(h => h.CalendarId == created.Value).ToListAsync();
        Assert.Equal(32, entries.Count); // 16 in 2027 + 16 in 2028
        Assert.Contains(entries, h => h.Date == new DateOnly(2028, 6, 23) && h.Name == "Midsummer Eve");
        Assert.True(await db.AuditEntries.AnyAsync(a => a.EntityType == nameof(HolidayCalendar) && a.EntityId == created.Value.ToString()));
        Assert.True(await db.AuditEntries.CountAsync(a => a.EntityType == nameof(Domain.Holidays.Holiday) && a.CorrelationId == actor.CorrelationId) >= 32);

        var details = await service.GetAsync(created.Value, 2028);
        Assert.Equal([2027, 2028], details.Value!.Years);
        Assert.Equal(16, details.Value.Entries.Count);
    }

    [Fact]
    public async Task SiteAdmin_AndRegularUser_CannotManageCalendars()
    {
        var world = await ArrangeAsync();

        foreach (var roles in new[] { BookingActor.AdminOf(world.Site.Id), [] })
        {
            await using var actor = Act(world.User, roles);
            var service = actor.Create<HolidayCalendarAdminService>();

            Assert.Equal(AdminOutcome.Forbidden, (await service.ListAsync()).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.CreateAsync("Nope " + TestData.UniqueSuffix(), "SE")).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.GenerateYearAsync(world.CalendarId, 2028)).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.ImportAsync(world.CalendarId, "2028-01-01,New Year")).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.AddEntryAsync(world.CalendarId, new DateOnly(2028, 1, 2), "x")).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.DeleteAsync(world.CalendarId)).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.SetReminderAsync(true)).Outcome);
            Assert.Empty(await service.GetMissingAsync());
        }
    }

    [Fact]
    public async Task GenerateAndImport_AddOnlyMissingDates_AndKeepEditedOnes()
    {
        var world = await ArrangeAsync();
        await using var actor = Act(world.User, BookingActor.GlobalAdmin());
        var service = actor.Create<HolidayCalendarAdminService>();
        var id = (await service.CreateAsync("Bavaria " + TestData.UniqueSuffix(), "DE-BY")).Value;

        // An edited entry (own name) survives regeneration; a deleted one comes back.
        await using (var _ = Arrange(out var db))
        {
            var christmas = await db.Holidays.SingleAsync(h => h.CalendarId == id && h.Date == new DateOnly(2027, 12, 25));
            christmas.Rename("Christmas (office)");
            db.Holidays.Remove(await db.Holidays.SingleAsync(h => h.CalendarId == id && h.Date == new DateOnly(2027, 8, 15)));
            await db.SaveChangesAsync();
        }

        var generated = await service.GenerateYearAsync(id, 2027);
        Assert.Equal((1, 12), (generated.Value!.Added, generated.Value.AlreadyPresent));

        var imported = await service.ImportAsync(id, "date,name\n2027-12-24,Christmas Eve\n2027-12-25,Ignored\nbad,line\n");
        Assert.Equal((1, 1), (imported.Value!.Added, imported.Value.AlreadyPresent));
        Assert.Single(imported.Value.Problems);

        await using (var _ = Arrange(out var db))
        {
            Assert.Equal("Christmas (office)", (await db.Holidays.SingleAsync(h => h.CalendarId == id && h.Date == new DateOnly(2027, 12, 25))).Name);
            Assert.True(await db.Holidays.AnyAsync(h => h.CalendarId == id && h.Date == new DateOnly(2027, 8, 15)));
        }

        Assert.Equal(AdminOutcome.Invalid, (await service.ImportAsync(id, "nothing useful")).Outcome);
        Assert.Equal(AdminOutcome.Invalid, (await service.AddEntryAsync(id, new DateOnly(2027, 12, 24), "Twice")).Outcome);
        Assert.Equal(AdminOutcome.Invalid, (await service.GenerateYearAsync(world.CalendarId, 2027)).Outcome); // no rules
    }

    [Fact]
    public async Task ACalendarInUse_CannotBeDeleted_AnUnusedOneIsDeletedWithItsEntries()
    {
        var world = await ArrangeAsync();
        await using var actor = Act(world.User, BookingActor.GlobalAdmin());
        var service = actor.Create<HolidayCalendarAdminService>();

        Assert.Equal(AdminOutcome.Invalid, (await service.DeleteAsync(world.CalendarId)).Outcome);

        var unused = (await service.CreateAsync("Unused " + TestData.UniqueSuffix(), "DE")).Value;
        Assert.True((await service.DeleteAsync(unused)).Succeeded);
        await using var _ = Arrange(out var db);
        Assert.False(await db.Holidays.AnyAsync(h => h.CalendarId == unused));
        Assert.False(await db.HolidayCalendars.AnyAsync(c => c.Id == unused));
    }

    [Fact]
    public async Task CalendarNames_AreUniqueIgnoringCase()
    {
        var world = await ArrangeAsync();
        await using var actor = Act(world.User, BookingActor.GlobalAdmin());
        var service = actor.Create<HolidayCalendarAdminService>();
        var name = "Unique " + TestData.UniqueSuffix();

        Assert.True((await service.CreateAsync(name, null)).Succeeded);
        var duplicate = await service.CreateAsync(name.ToUpperInvariant(), null);
        Assert.Equal(AdminOutcome.Invalid, duplicate.Outcome);
        Assert.True(duplicate.Errors.ContainsKey("Name"));
    }

    // ---- site settings (Site Admin) -----------------------------------------------------------------------------

    [Fact]
    public async Task SiteAdmin_LinksACalendar_SwitchesAHolidayOff_AndAddsAClosureDay()
    {
        var world = await ArrangeAsync(linkCalendar: false);
        await using var actor = Act(world.User, BookingActor.AdminOf(world.Site.Id));
        var service = actor.Create<SiteHolidayAdminService>();

        Assert.True((await service.SetCalendarAsync(world.Site.Id, world.CalendarId)).Succeeded);
        Assert.True((await service.SetHolidayOffAsync(world.Site.Id, new DateOnly(2027, 10, 7), off: true)).Succeeded);
        Assert.True((await service.AddClosureDayAsync(world.Site.Id, new DateOnly(2027, 10, 8), "Office move")).Succeeded);
        Assert.Equal(AdminOutcome.Invalid, (await service.SetHolidayOffAsync(world.Site.Id, new DateOnly(2027, 10, 11), off: true)).Outcome);
        Assert.Equal(AdminOutcome.Invalid, (await service.AddClosureDayAsync(world.Site.Id, new DateOnly(2027, 10, 8), "Again")).Outcome);

        var days = await actor.Resolve<ISiteHolidays>().GetAsync(world.Site.Id, new DateOnly(2027, 10, 1), new DateOnly(2027, 10, 31));
        Assert.Equal(new Dictionary<DateOnly, string> { [Holiday] = "Test Day", [new DateOnly(2027, 10, 8)] = "Office move" }, days);

        var settings = (await service.GetAsync(world.Site.Id, 2027)).Value!;
        Assert.Equal(world.CalendarId, settings.CalendarId);
        Assert.Contains(settings.Holidays, h => h.Date == new DateOnly(2027, 10, 7) && h.IsOff);
        var closure = Assert.Single(settings.ClosureDays);

        Assert.True((await service.SetHolidayOffAsync(world.Site.Id, new DateOnly(2027, 10, 7), off: false)).Succeeded);
        Assert.True((await service.DeleteClosureDayAsync(closure.Id)).Succeeded);
        Assert.True((await service.SetCalendarAsync(world.Site.Id, null)).Succeeded);
        Assert.Empty(await actor.Resolve<ISiteHolidays>().GetAsync(world.Site.Id, new DateOnly(2027, 10, 1), new DateOnly(2027, 10, 31)));

        await using var _ = Arrange(out var db);
        Assert.True(await db.AuditEntries.AnyAsync(a => a.EntityType == nameof(SiteClosureDay) && a.SiteId == world.Site.Id));
        Assert.True(await db.AuditEntries.AnyAsync(a => a.EntityType == nameof(SiteHolidayOptOut) && a.SiteId == world.Site.Id));
    }

    [Fact]
    public async Task SiteHolidays_AreForbiddenOutsideTheSite_ButAllowedForGlobalAdmins()
    {
        var world = await ArrangeAsync();
        Guid closureId;
        await using (var _ = Arrange(out var db))
        {
            var closure = SiteClosureDay.Create(world.Site.Id, new DateOnly(2027, 10, 20), "Bridge day");
            db.SiteClosureDays.Add(closure);
            await db.SaveChangesAsync();
            closureId = closure.Id;
        }

        foreach (var roles in new[] { BookingActor.AdminOf(world.OtherSite.Id), BookingActor.ManagerOf(world.Site.Id), [] })
        {
            await using var actor = Act(world.User, roles);
            var service = actor.Create<SiteHolidayAdminService>();
            Assert.Equal(AdminOutcome.Forbidden, (await service.GetAsync(world.Site.Id)).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.SetCalendarAsync(world.Site.Id, null)).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.SetHolidayOffAsync(world.Site.Id, Holiday, true)).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.AddClosureDayAsync(world.Site.Id, new DateOnly(2027, 10, 21), "x")).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await service.DeleteClosureDayAsync(closureId)).Outcome);
        }

        await using var global = Act(world.User, BookingActor.GlobalAdmin());
        Assert.True((await global.Create<SiteHolidayAdminService>().DeleteClosureDayAsync(closureId)).Succeeded);
    }

    // ---- booking ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task BookingAHoliday_NeedsAConfirmation()
    {
        var world = await ArrangeAsync();
        await using var actor = Act(world.User);

        var unconfirmed = await actor.Service.CreateAsync(new CreateBookingInput(world.Desks[0].Id, new BookingRequest(BookingSlot.FullDay, Holiday)));
        Assert.Equal(BookingOutcome.HolidayNotConfirmed, unconfirmed.Outcome);
        Assert.Equal("Test Day", unconfirmed.Holiday);
        Assert.Contains("Wed 6 Oct is Test Day", unconfirmed.Message, StringComparison.Ordinal);

        var confirmed = await actor.Service.CreateAsync(
            new CreateBookingInput(world.Desks[0].Id, new BookingRequest(BookingSlot.FullDay, Holiday), ConfirmHoliday: true));
        Assert.True(confirmed.Succeeded);

        // An ordinary day needs nothing.
        Assert.True((await actor.Service.CreateAsync(new CreateBookingInput(world.Desks[0].Id, new BookingRequest(BookingSlot.FullDay, Tuesday)))).Succeeded);
    }

    [Fact]
    public async Task AClosureDay_AlsoNeedsAConfirmation_ASwitchedOffHolidayDoesNot()
    {
        var world = await ArrangeAsync();
        await using (var _ = Arrange(out var db))
        {
            db.SiteClosureDays.Add(SiteClosureDay.Create(world.Site.Id, new DateOnly(2027, 10, 11), "Office move"));
            db.SiteHolidayOptOuts.Add(SiteHolidayOptOut.Create(world.Site.Id, Holiday));
            await db.SaveChangesAsync();
        }

        await using var actor = Act(world.User);
        var closure = await actor.Service.CreateAsync(new CreateBookingInput(world.Desks[0].Id, new BookingRequest(BookingSlot.FullDay, new DateOnly(2027, 10, 11))));
        Assert.Equal(BookingOutcome.HolidayNotConfirmed, closure.Outcome);
        Assert.Equal("Office move", closure.Holiday);

        Assert.True((await actor.Service.CreateAsync(new CreateBookingInput(world.Desks[0].Id, new BookingRequest(BookingSlot.FullDay, Holiday)))).Succeeded);
    }

    [Fact]
    public async Task MovingOntoAHoliday_NeedsAConfirmation_ButNotWithinTheSameDay()
    {
        var world = await ArrangeAsync();
        await using var actor = Act(world.User);
        var booking = (await actor.Service.CreateAsync(new CreateBookingInput(world.Desks[0].Id, new BookingRequest(BookingSlot.FullDay, Tuesday)))).Booking!;

        var unconfirmed = await actor.Service.RescheduleAsync(booking.Id, new RescheduleBookingInput(world.Desks[0].Id, new BookingRequest(BookingSlot.FullDay, Holiday)));
        Assert.Equal(BookingOutcome.HolidayNotConfirmed, unconfirmed.Outcome);

        var moved = await actor.Service.RescheduleAsync(
            booking.Id, new RescheduleBookingInput(world.Desks[0].Id, new BookingRequest(BookingSlot.FullDay, Holiday), ConfirmHoliday: true));
        Assert.True(moved.Succeeded);

        // Another desk on the same holiday: already confirmed when it was moved there.
        var otherDesk = await actor.Service.RescheduleAsync(booking.Id, new RescheduleBookingInput(world.Desks[1].Id, new BookingRequest(BookingSlot.Morning, Holiday)));
        Assert.True(otherDesk.Succeeded);
    }

    [Fact]
    public async Task GridAndPicker_NameTheHoliday_AndKeepItBookable()
    {
        var world = await ArrangeAsync();
        await using var actor = Act(world.User);
        var queries = actor.Create<DeskAvailabilityQueries>();

        var floor = await queries.GetFloorAvailabilityAsync(world.FloorId, new BookingSelection(Holiday, BookingSlot.FullDay));
        Assert.Equal("Test Day", floor!.Holiday);
        Assert.True(floor.CanBook);
        Assert.Equal("Test Day", floor.Holidays[Holiday]);
        Assert.Null((await queries.GetFloorAvailabilityAsync(world.FloorId, new BookingSelection(Tuesday, BookingSlot.FullDay)))!.Holiday);

        var days = await queries.GetDeskDaysAsync(world.Desks[0].Id, new BookingSelection(Tuesday, BookingSlot.FullDay));
        var day = Assert.Single(days!.Days, d => d.Date == Holiday);
        Assert.Equal((DeskDayStatus.Free, "Test Day"), (day.Status, day.Holiday));
        Assert.All(days.Days.Where(d => d.Date != Holiday && d.Date != new DateOnly(2027, 10, 7)), d => Assert.Null(d.Holiday));
    }

    [Fact]
    public async Task Attendance_CountsHolidaysAsClosedDays()
    {
        var world = await ArrangeAsync();
        await using var actor = Act(world.User, BookingActor.AdminOf(world.Site.Id));

        var attendance = await actor.Create<AttendanceQueries>().GetReportAsync(
            new AttendanceFilter(world.Site.Id, new DateOnly(2027, 10, 1), new DateOnly(2027, 10, 31)));

        // October 2027: 21 weekdays, minus the two test holidays (Wed 6 and Thu 7 Oct).
        Assert.Equal(19, attendance.Value!.OpenDays);
    }

    // ---- reminder -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Reminder_ListsTheMissingYear_AndEmailsSubscribedGlobalAdminsOnce()
    {
        var world = await ArrangeAsync();
        User admin, siteAdmin;
        await using (var _ = Arrange(out var db))
        {
            admin = AddMailUser(db);
            siteAdmin = AddMailUser(db);
            db.UserRoleAssignments.Add(UserRoleAssignment.GrantGlobalAdmin(admin.Id));
            db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteAdmin(siteAdmin.Id, world.Site.Id));
            db.HolidayReminderSubscriptions.Add(HolidayReminderSubscription.Create(admin.Id));
            db.HolidayReminderSubscriptions.Add(HolidayReminderSubscription.Create(siteAdmin.Id)); // lost the right meanwhile
            await db.SaveChangesAsync();
        }

        await using (var actor = Act(admin, BookingActor.GlobalAdmin()))
        {
            var missing = await actor.Create<HolidayCalendarAdminService>().GetMissingAsync();
            var mine = Assert.Single(missing, m => m.CalendarId == world.CalendarId);
            Assert.Equal(2028, mine.Year);
            Assert.Contains(world.Site.Name, mine.SiteNames);
        }

        var sender = new RecordingEmailSender();
        await RunReminderAsync(sender);
        await RunReminderAsync(sender);

        var mail = Assert.Single(sender.To(admin));
        Assert.Contains("2028", mail.Subject, StringComparison.Ordinal);
        Assert.Contains(world.CalendarName, mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("https://booking.company.example/ob/Admin/Holidays", mail.TextBody, StringComparison.Ordinal);
        Assert.Empty(sender.To(siteAdmin));

        await using var __ = Arrange(out var check);
        var skipped = await check.HolidayReminderDeliveries.SingleAsync(d => d.UserId == siteAdmin.Id && d.Year == 2028);
        Assert.Equal(ReportMailStatus.Skipped, skipped.Status);
        Assert.Equal(HolidayReminderService.NotGlobalAdmin, skipped.LastError);
    }

    [Fact]
    public async Task Reminder_Subscription_IsPerGlobalAdmin()
    {
        var world = await ArrangeAsync();
        await using var actor = Act(world.User, BookingActor.GlobalAdmin());
        var service = actor.Create<HolidayCalendarAdminService>();

        Assert.True((await service.SetReminderAsync(true)).Succeeded);
        Assert.True((await service.SetReminderAsync(true)).Succeeded); // idempotent
        Assert.True((await service.ListAsync()).Value!.ReminderSubscribed);
        Assert.True((await service.SetReminderAsync(false)).Succeeded);
        Assert.False((await service.ListAsync()).Value!.ReminderSubscribed);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private sealed record World(
        Site Site, Site OtherSite, Guid FloorId, List<Desk> Desks, User User, Guid CalendarId, string CalendarName);

    /// <summary>
    /// A site with an open weekday policy, linked (unless <paramref name="linkCalendar"/> is off) to a hand-made calendar
    /// with "Test Day" (Wed 6 Oct 2027) and "Second Day" (Thu 7 Oct) and no entries for 2028.
    /// </summary>
    private async Task<World> ArrangeAsync(bool linkCalendar = true)
    {
        await using var _ = Arrange(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 2);
        var (otherSite, _, _) = TestData.AddSiteWithDesks(db, 1);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var calendar = HolidayCalendar.Create("Test calendar " + TestData.UniqueSuffix(), null);
        db.HolidayCalendars.Add(calendar);
        db.Holidays.Add(Domain.Holidays.Holiday.Create(calendar.Id, Holiday, "Test Day"));
        db.Holidays.Add(Domain.Holidays.Holiday.Create(calendar.Id, new DateOnly(2027, 10, 7), "Second Day"));
        if (linkCalendar)
        {
            site.SetHolidayCalendar(calendar.Id);
        }

        var user = TestData.AddUser(db);
        await db.SaveChangesAsync();
        var floorId = await db.Areas.Where(a => a.Id == area.Id).Select(a => a.FloorId).SingleAsync();
        return new World(site, otherSite, floorId, desks, user, calendar.Id, calendar.Name);
    }

    private static User AddMailUser(AppDbContext db)
    {
        var user = TestData.AddUser(db);
        var name = "Mail " + TestData.UniqueSuffix();
        user.UpdateFromDirectory(user.DomainUsername, name, name.Replace(' ', '.').ToLowerInvariant() + "@company.example", null, Now);
        return user;
    }

    private async Task RunReminderAsync(RecordingEmailSender sender)
    {
        var scope = factory.Services.CreateAsyncScope();
        await using var _ = scope;
        var options = Options.Create(new ReportMailOptions { Enabled = true, BaseUrl = "https://booking.company.example/ob" });
        await ActivatorUtilities.CreateInstance<HolidayReminderService>(scope.ServiceProvider, _clock, sender, options).RunAsync();
    }

    private BookingActor Act(User user, params System.Security.Claims.Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);

    private AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
