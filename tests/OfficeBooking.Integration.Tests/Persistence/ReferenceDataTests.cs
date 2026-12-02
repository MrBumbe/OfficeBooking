using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Infrastructure.Persistence.Seeding;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Persistence;

/// <summary>First-run reference data in every environment (T24, ADR-059): the global default booking policy.</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class ReferenceDataTests(PostgresWebApplicationFactory factory)
{
    [Fact]
    public async Task Startup_OnFreshDatabase_CreatesGlobalDefaultPolicyWithBuiltInDefaults_Audited()
    {
        await using var host = await FreshHostAsync();

        var policy = await WaitForGlobalPolicyAsync(host);

        Assert.Equal(BookingPolicySettings.Default, policy.Settings);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entry = await db.AuditEntries.SingleAsync(e => e.EntityId == policy.Id.ToString());
        Assert.Equal(AuditActions.Created, entry.Action);
        Assert.Equal(ICurrentActor.SystemName, entry.Username);
        Assert.Null(entry.SiteId);
    }

    [Fact]
    public async Task Ensure_WhenGlobalPolicyExists_DoesNothing()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var before = await db.BookingPolicies.AsNoTracking().SingleAsync(p => p.SiteId == null);

        var created = await ReferenceDataSeeder.EnsureAsync(db, CancellationToken.None);

        Assert.False(created);
        var after = await db.BookingPolicies.AsNoTracking().SingleAsync(p => p.SiteId == null);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(before.ModifiedAt, after.ModifiedAt);
    }

    [Fact]
    public async Task Ensure_RunConcurrently_CreatesExactlyOnePolicy()
    {
        // Several servers starting at the same time: the unique index (NULLS NOT DISTINCT) lets one insert win.
        await using var host = await FreshHostAsync(("Database:EnsureReferenceData", "false"));
        var scopes = Enumerable.Range(0, 5).Select(_ => host.Services.CreateAsyncScope()).ToList();
        try
        {
            var results = await Task.WhenAll(scopes.Select(s =>
                ReferenceDataSeeder.EnsureAsync(s.ServiceProvider.GetRequiredService<AppDbContext>(), CancellationToken.None)));

            Assert.Single(results, created => created);
        }
        finally
        {
            foreach (var scope in scopes)
            {
                await scope.DisposeAsync();
            }
        }

        await using var check = host.Services.CreateAsyncScope();
        Assert.Equal(1, await check.ServiceProvider.GetRequiredService<AppDbContext>().BookingPolicies.CountAsync(p => p.SiteId == null));
    }

    [Fact]
    public async Task Startup_WithReferenceDataDisabled_CreatesNothing()
    {
        await using var host = await FreshHostAsync(("Database:EnsureReferenceData", "false"));

        await Task.Delay(TimeSpan.FromSeconds(1));

        await using var scope = host.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().BookingPolicies.AnyAsync());
    }

    private async Task<WebApplicationFactory<Program>> FreshHostAsync(params (string Key, string Value)[] settings)
    {
        var connectionString = await factory.CreateEmptyDatabaseAsync();
        var host = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:OfficeBooking", connectionString);
            b.UseSetting("Database:SeedDevData", "false"); // migrate only – like a fresh production database
            foreach (var (key, value) in settings)
            {
                b.UseSetting(key, value);
            }
        });
        _ = host.Services; // starts the host → migrates, then the background job runs
        return host;
    }

    private static async Task<BookingPolicy> WaitForGlobalPolicyAsync(WebApplicationFactory<Program> host)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var policy = await scope.ServiceProvider.GetRequiredService<AppDbContext>().BookingPolicies.AsNoTracking()
                .SingleOrDefaultAsync(p => p.SiteId == null);
            if (policy is not null)
            {
                return policy;
            }

            Assert.True(DateTime.UtcNow < deadline, "The global default policy was not created within 15 s.");
            await Task.Delay(200);
        }
    }
}
