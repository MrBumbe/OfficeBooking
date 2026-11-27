using System.Globalization;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;

namespace OfficeBooking.Integration.Tests.Fixtures;

/// <summary>
/// Creates isolated fictional data (unique codes/SIDs per call) so tests sharing one database never collide
/// with each other or with the seeded dev data.
/// </summary>
internal static class TestData
{
    /// <summary>A fixed instant far enough in the future that bookings never count as "ended".</summary>
    public static readonly DateTimeOffset FutureDay = new(2031, 3, 3, 0, 0, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    public static string UniqueSuffix() => Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    /// <summary>Adds a site with one building/floor/area and <paramref name="deskCount"/> desks (not saved).</summary>
    public static (Site Site, Area Area, List<Desk> Desks) AddSiteWithDesks(AppDbContext db, int deskCount = 2)
    {
        var site = Site.Create("Site " + UniqueSuffix(), "T" + UniqueSuffix(), "Europe/Stockholm");
        var building = Building.Create(site.Id, "Building");
        var floor = Floor.Create(building.Id, "Floor 1");
        var area = Area.Create(floor.Id, "Area");
        var desks = Enumerable.Range(1, deskCount)
            .Select(n => Desk.Create(site.Id, area.Id, "D" + n.ToString("00", CultureInfo.InvariantCulture)))
            .ToList();

        db.AddRange(site, building, floor, area);
        db.Desks.AddRange(desks);

        // Sites are closed by default (T17k): every test user is in "Domain Users" (fake directory), like in AD.
        db.SiteAccessGrants.Add(SiteAccessGrant.ForGroup(site.Id, "Domain Users"));
        return (site, area, desks);
    }

    /// <summary>
    /// Adds a user with a unique fake SID (not saved). The name sorts after the seeded <c>DOMAIN\test.*</c> users, so
    /// user lists capped by name (e.g. the dev user switcher) keep showing the seeded accounts however many tests ran.
    /// </summary>
    public static User AddUser(AppDbContext db)
    {
        var suffix = UniqueSuffix();
        var rid = Random.Shared.NextInt64(100_000, 999_999_999).ToString(CultureInfo.InvariantCulture);
        var user = User.Create($"S-1-5-21-1-2-3-{rid}", $"DOMAIN\\zz.test.{suffix.ToLowerInvariant()}", "Test " + suffix, null, null, Now);
        db.Users.Add(user);
        return user;
    }

    public static DateTimeOffset At(int hour) => FutureDay.AddHours(hour);
}
