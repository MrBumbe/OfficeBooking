using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Security;

/// <summary>
/// ADR-025: the last way to become Global Admin cannot be removed. Runs on a fresh database without seed data, with or
/// without a configuration group, so the seeded Global Admin does not count.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class GlobalAdminPathTests(PostgresWebApplicationFactory factory)
{
    [Fact]
    public async Task LastAssignedGlobalAdmin_CannotBeRevokedOrDeactivated()
    {
        using var host = await FreshHostAsync();
        var (admin, other) = await AddUsersAsync(host, adminCount: 1);

        await using var scope = host.Services.CreateAsyncScope();
        var service = Service(scope, configGroups: [], actorId: other);

        var revoke = await service.SetGlobalAdminAsync(admin, grant: false);
        var deactivate = await service.SetUserActiveAsync(admin, active: false);

        Assert.Equal(AdminOutcome.Invalid, revoke.Outcome);
        Assert.Contains("last way", revoke.Errors[string.Empty], StringComparison.Ordinal);
        Assert.Equal(AdminOutcome.Invalid, deactivate.Outcome);
        Assert.True(await IsAssignedAsync(host, admin));
    }

    [Fact]
    public async Task GlobalAdmin_CanBeRevoked_WhenAnotherPathExists()
    {
        using var host = await FreshHostAsync();
        var (admin, other) = await AddUsersAsync(host, adminCount: 2);

        await using var scope = host.Services.CreateAsyncScope();

        // Another assigned admin exists.
        Assert.True((await Service(scope, [], other).SetGlobalAdminAsync(admin, grant: false)).Succeeded);
        Assert.False(await IsAssignedAsync(host, admin));
    }

    [Fact]
    public async Task ConfigurationGroup_CountsAsAPath()
    {
        using var host = await FreshHostAsync();
        var (admin, other) = await AddUsersAsync(host, adminCount: 1);

        await using var scope = host.Services.CreateAsyncScope();
        var result = await Service(scope, ["OB-GlobalAdmins"], other).SetGlobalAdminAsync(admin, grant: false);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task LastGuiGroup_CannotBeRemoved_WhenNobodyIsAssigned()
    {
        using var host = await FreshHostAsync();
        var (_, other) = await AddUsersAsync(host, adminCount: 0);
        Guid mappingId;
        await using (var setup = host.Services.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<AppDbContext>();
            var mapping = RoleGroupMapping.ForGlobalAdmin("OB-Only-Path");
            db.RoleGroupMappings.Add(mapping);
            await db.SaveChangesAsync();
            mappingId = mapping.Id;
        }

        await using var scope = host.Services.CreateAsyncScope();
        var result = await Service(scope, [], other).RemoveGroupMappingAsync(mappingId);

        Assert.Equal(AdminOutcome.Invalid, result.Outcome);
        await using var check = host.Services.CreateAsyncScope();
        Assert.True(await check.ServiceProvider.GetRequiredService<AppDbContext>().RoleGroupMappings.AnyAsync(m => m.Id == mappingId));
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private async Task<WebApplicationFactory<Program>> FreshHostAsync()
    {
        var connectionString = await factory.CreateEmptyDatabaseAsync();
        var host = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:OfficeBooking", connectionString);
            b.UseSetting("Database:SeedDevData", "false"); // migrate only
        });
        _ = host.Services; // starts the host → migrates
        return host;
    }

    /// <summary>
    /// Adds <paramref name="adminCount"/> users with a Global Admin assignment (returns the first) and one regular user
    /// acting as the caller.
    /// </summary>
    private static async Task<(Guid Admin, Guid Other)> AddUsersAsync(WebApplicationFactory<Program> host, int adminCount)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var admins = Enumerable.Range(0, adminCount).Select(_ => TestData.AddUser(db)).ToList();
        var other = TestData.AddUser(db);
        db.UserRoleAssignments.AddRange(admins.Select(a => UserRoleAssignment.GrantGlobalAdmin(a.Id)));
        await db.SaveChangesAsync();
        return (admins.FirstOrDefault()?.Id ?? Guid.Empty, other.Id);
    }

    private static UserAdminService Service(AsyncServiceScope scope, string[] configGroups, Guid actorId)
    {
        var options = new AdminAccessOptions();
        foreach (var group in configGroups)
        {
            options.GlobalAdminGroups.Add(group);
        }

        var sp = scope.ServiceProvider;
        return new UserAdminService(
            sp.GetRequiredService<AppDbContext>(),
            new GlobalAdminScope(),
            new Actor(actorId),
            sp.GetRequiredService<IDirectoryService>(),
            new NoUserAccessCache(),
            sp.GetRequiredService<IClock>(),
            Options.Create(options),
            NullLogger<UserAdminService>.Instance);
    }

    private static async Task<bool> IsAssignedAsync(WebApplicationFactory<Program> host, Guid userId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().UserRoleAssignments
            .AnyAsync(a => a.UserId == userId && a.Role == AppRole.GlobalAdmin);
    }

    private sealed class GlobalAdminScope : IAccessScope
    {
        public bool IsGlobalAdmin => true;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = new HashSet<Guid>();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = new HashSet<Guid>();
    }

    private sealed class Actor(Guid userId) : ICurrentActor
    {
        public Guid? UserId { get; } = userId;

        public string Name => "DOMAIN\\test.actor";
    }
}
