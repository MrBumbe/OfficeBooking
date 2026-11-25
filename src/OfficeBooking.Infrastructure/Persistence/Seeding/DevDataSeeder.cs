using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Settings;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Infrastructure.Persistence.Seeding;

/// <summary>
/// Fictional development/test data: 2 sites, their hierarchy, 40 desks, test users with roles, the global
/// default policy, one site override, default app settings and a few upcoming bookings.
/// Runs only on an empty database (no sites) and only in Development/Testing (guarded at startup).
/// </summary>
internal static class DevDataSeeder
{
    /// <summary>Placeholder domain for seeded test users (never a real domain).</summary>
    public const string Domain = "DOMAIN";

    /// <summary>Seeded users: username suffix, display name, home site code.</summary>
    public static readonly IReadOnlyList<(string Name, string DisplayName, string HomeSite)> TestUsers =
    [
        ("test.user1", "Test User One", "ALPHA"),
        ("test.user2", "Test User Two", "ALPHA"),
        ("test.user3", "Test User Three", "BETA"),
        ("test.siteadmin.alpha", "Test Site Admin Alpha", "ALPHA"),
        ("test.siteadmin.beta", "Test Site Admin Beta", "BETA"),
        ("test.globaladmin", "Test Global Admin", "ALPHA"),
    ];

    /// <returns><c>true</c> if data was inserted; <c>false</c> if the database already had sites.</returns>
    public static async Task<bool> SeedAsync(AppDbContext db, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        if (await db.Sites.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var alpha = Site.Create("Site Alpha", "ALPHA", "Europe/Stockholm", "1 Example Street, Alpha City");
        var beta = Site.Create("Site Beta", "BETA", "America/New_York", "200 Sample Avenue, Beta Town");
        db.Sites.AddRange(alpha, beta);

        var desks = new List<Desk>();
        var alphaHouse = Building.Create(alpha.Id, "Alpha House");
        db.Buildings.Add(alphaHouse);
        for (var floorNumber = 1; floorNumber <= 2; floorNumber++)
        {
            var floor = Floor.Create(alphaHouse.Id, $"Floor {floorNumber}", floorNumber);
            db.Floors.Add(floor);
            desks.AddRange(AddAreaWithDesks(db, alpha, floor, "North", $"{floorNumber}N", 1, 6));
            desks.AddRange(AddAreaWithDesks(db, alpha, floor, "South", $"{floorNumber}S", 2, 6));
        }

        var betaTower = Building.Create(beta.Id, "Beta Tower");
        db.Buildings.Add(betaTower);
        var floor10 = Floor.Create(betaTower.Id, "Floor 10", 10);
        db.Floors.Add(floor10);
        desks.AddRange(AddAreaWithDesks(db, beta, floor10, "East", "10E", 1, 8));
        desks.AddRange(AddAreaWithDesks(db, beta, floor10, "West", "10W", 2, 8));

        var sitesByCode = new Dictionary<string, Site>(StringComparer.Ordinal) { [alpha.Code] = alpha, [beta.Code] = beta };
        var users = new Dictionary<string, User>(StringComparer.Ordinal);
        for (var i = 0; i < TestUsers.Count; i++)
        {
            var (name, displayName, homeSite) = TestUsers[i];
            var user = User.Create(
                $"S-1-5-21-1000000000-2000000000-3000000000-{1001 + i}",
                $"{Domain}\\{name}",
                displayName,
                $"{name}@company.example",
                sitesByCode[homeSite].Name,
                nowUtc);
            user.SetHomeSite(sitesByCode[homeSite].Id);
            users[name] = user;
        }

        db.Users.AddRange(users.Values);
        db.UserRoleAssignments.AddRange(
            UserRoleAssignment.GrantSiteAdmin(users["test.siteadmin.alpha"].Id, alpha.Id),
            UserRoleAssignment.GrantSiteAdmin(users["test.siteadmin.beta"].Id, beta.Id),
            UserRoleAssignment.GrantGlobalAdmin(users["test.globaladmin"].Id));

        var globalPolicy = BookingPolicy.CreateGlobalDefault();
        var betaPolicy = BookingPolicy.CreateForSite(beta.Id, BookingPolicySettings.Default with
        {
            AllowedModes = BookingModes.All,
            WorkdayStart = new TimeOnly(7, 0),
            WorkdayEnd = new TimeOnly(19, 0),
            HalfDaySplit = new TimeOnly(13, 0),
            MaxDaysAhead = 30,
            CancellationCutoff = TimeSpan.FromHours(1),
        });
        db.BookingPolicies.AddRange(globalPolicy, betaPolicy);

        db.AppSettings.AddRange(
            AppSetting.Create("Logging:RetentionDays", "90", "Days to keep system_logs rows.", nowUtc),
            AppSetting.Create("Audit:RetentionDays", "730", "Days to keep audit_entries rows.", nowUtc));

        AddSampleBookings(db, globalPolicy, alpha, desks, users, nowUtc);

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static List<Desk> AddAreaWithDesks(AppDbContext db, Site site, Floor floor, string areaName, string prefix, int sortOrder, int count)
    {
        var area = Area.Create(floor.Id, areaName, sortOrder);
        db.Areas.Add(area);

        var desks = Enumerable.Range(1, count)
            .Select(n => Desk.Create(site.Id, area.Id, $"{prefix}{n:00}"))
            .ToList();
        db.Desks.AddRange(desks);
        return desks;
    }

    /// <summary>Full-day bookings on the next workday at Site Alpha, resolved through the domain policy.</summary>
    private static void AddSampleBookings(
        AppDbContext db, BookingPolicy policy, Site site, List<Desk> desks, Dictionary<string, User> users, DateTimeOffset nowUtc)
    {
        var zone = site.GetTimeZone();
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, zone).DateTime).AddDays(1);
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            date = date.AddDays(1);
        }

        var siteDesks = desks.Where(d => d.SiteId == site.Id).ToList();
        string[] bookers = ["test.user1", "test.user2", "test.siteadmin.alpha"];
        for (var i = 0; i < bookers.Length; i++)
        {
            var evaluation = policy.Evaluate(BookingRequest.FullDay(date), zone, nowUtc, activeBookingsForUser: 0);
            if (!evaluation.IsAllowed)
            {
                return;
            }

            db.Bookings.Add(Booking.Create(siteDesks[i].Id, users[bookers[i]].Id, evaluation.StartUtc!.Value, evaluation.EndUtc!.Value, nowUtc));
        }
    }
}
