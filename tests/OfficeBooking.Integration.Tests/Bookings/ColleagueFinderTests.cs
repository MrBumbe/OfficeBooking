using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Bookings;

/// <summary>
/// "Find colleague" (T17o, ADR-049): bookings are found only on sites the searcher reaches and where names are visible to
/// them; managers of a site that hides names still find people there; guests are never returned; the searcher's own
/// bookings always are. Also the term rules (minimum length, display name only, active users, result cap).
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class ColleagueFinderTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 2027-03-01 08:00 in Stockholm (CET).</summary>
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 7, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Tuesday = new(2027, 3, 2);

    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: TimeSpan.Zero);

    private readonly FakeClock _clock = new(Now);

    [Fact]
    public async Task VisibleSite_ReturnsActiveBookingsOfTheNextTwoWeeks_WithPlaceTimesAndView()
    {
        var world = await ArrangeAsync();
        await BookAsync(world.Desks[0].Id, world.Alice.Id, Tuesday, new TimeOnly(8, 0), new TimeOnly(17, 0));
        await BookAsync(world.Desks[1].Id, world.Alice.Id, Tuesday.AddDays(1), new TimeOnly(9, 30), new TimeOnly(11, 0));
        await BookAsync(world.Desks[0].Id, world.Alice.Id, Tuesday.AddDays(20), new TimeOnly(8, 0), new TimeOnly(17, 0)); // too far ahead
        await BookAsync(world.Desks[2].Id, world.Alice.Id, Tuesday, new TimeOnly(8, 0), new TimeOnly(17, 0), cancelled: true);
        await BookAsync(world.Desks[1].Id, world.Alice.Id, new DateOnly(2027, 2, 26), new TimeOnly(8, 0), new TimeOnly(17, 0)); // ended

        var result = await SearchAsync(world.Viewer, world.Alice.DisplayName.ToLowerInvariant());

        var person = Assert.Single(result.People);
        Assert.Equal(world.Alice.DisplayName, person.DisplayName);
        Assert.False(person.IsMe);
        Assert.Collection(
            person.Bookings,
            fullDay =>
            {
                Assert.Equal(world.Desks[0].Id, fullDay.DeskId);
                Assert.Equal(world.FloorId, fullDay.FloorId);
                Assert.Equal(world.Site.Name, fullDay.SiteName);
                Assert.Equal(new DateTime(2027, 3, 2, 8, 0, 0), fullDay.StartLocal);
                Assert.Equal(BookingRequest.FullDay(Tuesday), fullDay.View);
            },
            custom =>
            {
                Assert.Equal(world.Desks[1].Id, custom.DeskId);
                Assert.Equal(BookingRequest.Custom(Tuesday.AddDays(1), new TimeOnly(9, 30), new TimeOnly(11, 0)), custom.View);
            });
    }

    [Fact]
    public async Task SiteThatHidesNames_IsNotSearchable_ExceptForItsManagers()
    {
        var world = await ArrangeAsync(showNames: false);
        await BookAsync(world.Desks[0].Id, world.Alice.Id, Tuesday, new TimeOnly(8, 0), new TimeOnly(17, 0));

        var asUser = Assert.Single((await SearchAsync(world.Viewer, world.Alice.DisplayName)).People);
        Assert.Empty(asUser.Bookings); // the person exists, the booking is not shown

        foreach (var roles in new[] { BookingActor.ManagerOf(world.Site.Id), BookingActor.AdminOf(world.Site.Id), BookingActor.GlobalAdmin() })
        {
            var asManager = Assert.Single((await SearchAsync(world.Viewer, world.Alice.DisplayName, roles)).People);
            Assert.Single(asManager.Bookings);
        }

        var otherManager = Assert.Single((await SearchAsync(world.Viewer, world.Alice.DisplayName, BookingActor.ManagerOf(Guid.CreateVersion7()))).People);
        Assert.Empty(otherManager.Bookings);
    }

    [Fact]
    public async Task SiteTheSearcherDoesNotReach_IsNotSearchable()
    {
        var world = await ArrangeAsync(openToDomainUsers: false);
        await BookAsync(world.Desks[0].Id, world.Alice.Id, Tuesday, new TimeOnly(8, 0), new TimeOnly(17, 0));

        var person = Assert.Single((await SearchAsync(world.Viewer, world.Alice.DisplayName)).People);

        Assert.Empty(person.Bookings);
    }

    [Fact]
    public async Task Guests_AreNeverReturned_NotEvenUnderTheirHost()
    {
        var world = await ArrangeAsync();
        var guestName = "Guest " + TestData.UniqueSuffix();
        await BookAsync(world.Desks[0].Id, world.Alice.Id, Tuesday, new TimeOnly(8, 0), new TimeOnly(17, 0), guest: guestName);

        Assert.Empty((await SearchAsync(world.Viewer, guestName, BookingActor.GlobalAdmin())).People);
        var host = Assert.Single((await SearchAsync(world.Viewer, world.Alice.DisplayName, BookingActor.GlobalAdmin())).People);
        Assert.Empty(host.Bookings);
    }

    [Fact]
    public async Task OwnBookings_AreAlwaysFound_EvenOnAHiddenUnreachableSite()
    {
        var world = await ArrangeAsync(showNames: false, openToDomainUsers: false);
        await BookAsync(world.Desks[0].Id, world.Alice.Id, Tuesday, new TimeOnly(8, 0), new TimeOnly(17, 0));

        var me = Assert.Single((await SearchAsync(world.Alice, world.Alice.DisplayName)).People);

        Assert.True(me.IsMe);
        Assert.Single(me.Bookings);
    }

    [Fact]
    public async Task Term_TooShort_DisplayNameOnly_ActiveUsersOnly()
    {
        var world = await ArrangeAsync();
        User inactive;
        await using (var arrange = Arrange(out var db))
        {
            inactive = TestData.AddUser(db);
            inactive.Deactivate(Now);
            await db.SaveChangesAsync();
        }

        var tooShort = await SearchAsync(world.Viewer, " a ");
        Assert.True(tooShort.TooShort);
        Assert.Empty(tooShort.People);
        Assert.False((await SearchAsync(world.Viewer, "   ")).TooShort);

        Assert.Empty((await SearchAsync(world.Viewer, world.Alice.DomainUsername)).People); // sign-in name is not searchable
        Assert.Empty((await SearchAsync(world.Viewer, inactive.DisplayName)).People);
    }

    [Fact]
    public async Task Results_AreCappedAtMaxPeople()
    {
        var world = await ArrangeAsync();
        var token = "Cap" + TestData.UniqueSuffix();
        await using (var arrange = Arrange(out var db))
        {
            for (var i = 0; i <= ColleagueFinder.MaxPeople; i++)
            {
                var rid = Random.Shared.NextInt64(100_000, 999_999_999);
                db.Users.Add(User.Create($"S-1-5-21-9-8-7-{rid}", $"DOMAIN\\zz.cap.{token}.{i}", $"{token} Person {i:00}", null, null, Now));
            }

            await db.SaveChangesAsync();
        }

        var result = await SearchAsync(world.Viewer, token);

        Assert.True(result.Truncated);
        Assert.Equal(ColleagueFinder.MaxPeople, result.People.Count);
        Assert.Equal($"{token} Person 00", result.People[0].DisplayName);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record World(Site Site, Guid FloorId, List<Desk> Desks, User Alice, User Viewer);

    private async Task<World> ArrangeAsync(bool showNames = true, bool openToDomainUsers = true)
    {
        await using var arrange = Arrange(out var db);
        var (site, area, desks) = TestData.AddSiteWithDesks(db, 3);
        site.SetShowBookedBy(showNames);
        if (!openToDomainUsers)
        {
            db.SiteAccessGrants.RemoveRange(db.SiteAccessGrants.Local.Where(g => g.SiteId == site.Id).ToList());
        }

        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var world = new World(site, area.FloorId, desks, TestData.AddUser(db), TestData.AddUser(db));
        await db.SaveChangesAsync();
        return world;
    }

    /// <summary>A booking in Stockholm local time, saved directly.</summary>
    private async Task BookAsync(Guid deskId, Guid userId, DateOnly day, TimeOnly from, TimeOnly to, bool cancelled = false, string? guest = null)
    {
        await using var arrange = Arrange(out var db);
        var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(from), Stockholm), TimeSpan.Zero);
        var end = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(to), Stockholm), TimeSpan.Zero);
        var booking = guest is null
            ? Booking.Create(deskId, userId, start, end, Now.AddDays(-7))
            : Booking.CreateForGuest(deskId, userId, guest, null, start, end, Now.AddDays(-7));
        if (cancelled)
        {
            booking.Cancel(userId, Now.AddDays(-1));
        }

        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
    }

    private async Task<ColleagueSearchResult> SearchAsync(User searcher, string term, params System.Security.Claims.Claim[] roles)
    {
        await using var actor = BookingActor.Act(factory, searcher, _clock, roles);
        return await actor.Create<ColleagueFinder>().SearchAsync(term);
    }

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope Arrange(out AppDbContext db)
    {
        var (scope, context) = factory.CreateDbContext();
        db = context;
        return scope;
    }
}
