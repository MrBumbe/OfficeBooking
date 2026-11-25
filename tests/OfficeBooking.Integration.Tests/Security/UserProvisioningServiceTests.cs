using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Infrastructure.Security.Directory;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Security;

/// <summary>Directory refresh, rename handling and the current-actor mapping (T06).</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class UserProvisioningServiceTests(PostgresWebApplicationFactory factory)
{
    private static readonly UserIdentityOptions Options = new() { DirectoryRefreshInterval = TimeSpan.FromHours(1) };

    [Fact]
    public async Task ExistingUser_IsRefreshedFromDirectory_WhenDataIsOlderThanInterval()
    {
        var user = await CreateUserAsync(syncedAt: TestData.Now.AddHours(-2));
        var directory = new FakeDirectoryService([Account(user, "Renamed Display", "Site Beta")]);
        var clock = new FakeClock(TestData.Now);

        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var result = await Service(db, directory, clock).EnsureUserAsync(new SignedInIdentity(user.ObjectSid, user.DomainUsername));
            Assert.Equal("Renamed Display", result.DisplayName);
        }

        var stored = await LoadAsync(user.Id);
        Assert.Equal("Renamed Display", stored.DisplayName);
        Assert.Equal("Site Beta", stored.AdOffice);
        Assert.Equal(TestData.Now, stored.DirectorySyncedAt);
        Assert.Equal(TestData.Now, stored.LastSeenAt);
    }

    [Fact]
    public async Task ExistingUser_IsNotRefreshed_WithinInterval_ButRecordedAsSeen()
    {
        var user = await CreateUserAsync(syncedAt: TestData.Now.AddMinutes(-30));
        var directory = new FakeDirectoryService([Account(user, "Should Not Apply", null)]);
        var clock = new FakeClock(TestData.Now);

        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            await Service(db, directory, clock).EnsureUserAsync(new SignedInIdentity(user.ObjectSid, user.DomainUsername));
        }

        var stored = await LoadAsync(user.Id);
        Assert.Equal(user.DisplayName, stored.DisplayName);
        Assert.Equal(TestData.Now, stored.LastSeenAt);
        Assert.Equal(TestData.Now.AddMinutes(-30), stored.DirectorySyncedAt);
    }

    [Fact]
    public async Task RenamedAccount_UpdatesUsername_KeepsAttributes_WhenDirectoryUnavailable()
    {
        var user = await CreateUserAsync(syncedAt: TestData.Now.AddHours(-5));
        var newName = user.DomainUsername + ".renamed";
        var clock = new FakeClock(TestData.Now);

        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var result = await Service(db, new UnavailableDirectoryService(), clock)
                .EnsureUserAsync(new SignedInIdentity(user.ObjectSid.ToLowerInvariant(), newName));
            Assert.Equal(user.Id, result.Id); // matched by SID, case-insensitive
        }

        var stored = await LoadAsync(user.Id);
        Assert.Equal(newName, stored.DomainUsername);
        Assert.Equal(User.NormalizeUsername(newName), stored.NormalizedDomainUsername);
        Assert.Equal(user.DisplayName, stored.DisplayName);
    }

    [Fact]
    public async Task DeactivatedUser_IsReportedInactive()
    {
        var user = await CreateUserAsync(syncedAt: TestData.Now, deactivate: true);

        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var result = await Service(db, new UnavailableDirectoryService(), new FakeClock(TestData.Now))
                .EnsureUserAsync(new SignedInIdentity(user.ObjectSid, user.DomainUsername));
            Assert.False(result.IsActive);
        }
    }

    [Fact]
    public async Task CurrentActor_IsSignedInUser_OrSystemOutsideRequests()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var actor = scope.ServiceProvider.GetRequiredService<ICurrentActor>();
        var userId = Guid.CreateVersion7();

        accessor.HttpContext = null;
        Assert.Equal(ICurrentActor.SystemName, actor.Name);
        Assert.Null(actor.UserId);

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "DOMAIN\\test.user1"), new Claim(AppClaimTypes.UserId, userId.ToString())], "Negotiate");
        accessor.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        Assert.Equal("DOMAIN\\test.user1", actor.Name);
        Assert.Equal(userId, actor.UserId);

        accessor.HttpContext = null;
    }

    private static UserProvisioningService Service(AppDbContext db, IDirectoryService directory, FakeClock clock) =>
        new(db, directory, clock, Microsoft.Extensions.Options.Options.Create(Options), NullLogger<UserProvisioningService>.Instance);

    private static FakeDirectoryAccount Account(User user, string displayName, string? office) =>
        new(user.ObjectSid, user.DomainUsername.Split('\\')[1], displayName, office, null, []);

    private async Task<User> CreateUserAsync(DateTimeOffset syncedAt, bool deactivate = false)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = User.Create(TestAuthentication.NewSid(), $"DOMAIN\\test.p{TestData.UniqueSuffix().ToLowerInvariant()}", "Original Name", null, null, syncedAt);
        if (deactivate)
        {
            user.Deactivate(syncedAt);
        }

        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private async Task<User> LoadAsync(Guid id)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.Users.AsNoTracking().SingleAsync(u => u.Id == id);
    }
}
