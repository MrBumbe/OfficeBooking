using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Infrastructure.Persistence.Seeding;
using OfficeBooking.Infrastructure.Security.Directory;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Persistence;

[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class DevSeedTests(PostgresWebApplicationFactory factory)
{
    [Fact]
    public async Task Seed_CreatesFictionalSitesDesksUsersAndPolicies()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;

        var alpha = await db.Sites.SingleAsync(s => s.Code == "ALPHA");
        var beta = await db.Sites.SingleAsync(s => s.Code == "BETA");
        var seededDesks = await db.Desks.CountAsync(d => d.SiteId == alpha.Id || d.SiteId == beta.Id);
        var seededSids = FakeDirectoryAccounts.Seeded.Select(a => a.ObjectSid).ToList();
        var seededUsers = await db.Users.Where(u => seededSids.Contains(u.ObjectSid)).ToListAsync();
        var globalAdmin = seededUsers.Single(u => u.DomainUsername == "DOMAIN\\test.globaladmin");

        Assert.Equal("Europe/Stockholm", alpha.TimeZoneId);
        Assert.Equal("America/New_York", beta.TimeZoneId);
        Assert.Equal(40, seededDesks);
        Assert.Equal(seededSids.Count, seededUsers.Count);
        Assert.All(seededUsers, u => Assert.NotNull(u.HomeSiteId));
        Assert.True(await db.UserRoleAssignments.AnyAsync(a => a.UserId == globalAdmin.Id && a.Role == AppRole.GlobalAdmin));
        Assert.True(await db.BookingPolicies.AnyAsync(p => p.SiteId == null));
        Assert.True(await db.BookingPolicies.AnyAsync(p => p.SiteId == beta.Id));
    }

    [Fact]
    public async Task Seed_IsIdempotent()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var sitesBefore = await db.Sites.CountAsync();

        var seeded = await DevDataSeeder.SeedAsync(db, TestData.Now, CancellationToken.None);

        Assert.False(seeded);
        Assert.Equal(sitesBefore, await db.Sites.CountAsync());
    }
}

[Trait("Category", "Integration")]
public class DatabaseStartupGuardTests
{
    private const string DummyConnectionString = "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=not-a-secret";

    [Fact]
    public void Startup_WithUnsupportedProvider_FailsWithHelpfulMessage()
    {
        using var factory = CreateFactory("Testing", ("Database:Provider", "SqlServer"));

        var ex = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("SqlServer", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ADR-019", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_SeedDevDataInProduction_IsRefused()
    {
        using var factory = CreateFactory("Production", ("Database:SeedDevData", "true"));

        var ex = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains(nameof(DatabaseOptions.SeedDevData), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_InProductionWithDefaults_DoesNotTouchDatabase()
    {
        // Unreachable DB: startup must still succeed because Production neither migrates nor seeds (the reference data
        // job runs in the background and only logs a Warning when the database cannot be reached).
        using var factory = CreateFactory("Production");

        using var client = factory.CreateClient();

        Assert.NotNull(client);
    }

    private static WebApplicationFactory<Program> CreateFactory(string environment, params (string Key, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.UseSetting("ConnectionStrings:OfficeBooking", DummyConnectionString);
            foreach (var (key, value) in settings)
            {
                b.UseSetting(key, value);
            }
        });
}
