using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Security.Directory;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Roles (DB assignments, AD group, bootstrap list), policies, site scope and the /Admin area (T07).</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class AuthorizationTests(PostgresWebApplicationFactory factory)
{
    private const string User = "DOMAIN\\test.user1";
    private const string SiteAdminAlpha = "DOMAIN\\test.siteadmin.alpha";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    // ---- /Admin (RequireAnyAdmin) ----------------------------------------------------------------------------------

    [Fact]
    public async Task AdminArea_IsForbiddenForRegularUser()
    {
        using var client = ClientAs(User);

        using var response = await client.GetAsync(new Uri("/Admin", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AdminArea_SiteAdminSeesOnlyOwnSite()
    {
        using var client = ClientAs(SiteAdminAlpha);

        var html = await GetStringAsync(client, "/Admin", HttpStatusCode.OK);

        Assert.Contains("data-testid=\"admin-role\">Site admin<", html, StringComparison.Ordinal);
        Assert.Contains("Site Alpha", ScopeCard(html), StringComparison.Ordinal);
        Assert.DoesNotContain("Site Beta", ScopeCard(html), StringComparison.Ordinal);
        Assert.DoesNotContain("System settings", html, StringComparison.Ordinal); // global-only section hidden
    }

    [Fact]
    public async Task AdminArea_GlobalAdminSeesAllSites()
    {
        using var client = ClientAs(GlobalAdmin);

        var html = await GetStringAsync(client, "/Admin", HttpStatusCode.OK);

        Assert.Contains("data-testid=\"admin-role\">Global admin<", html, StringComparison.Ordinal);
        Assert.Contains("Site Alpha", ScopeCard(html), StringComparison.Ordinal);
        Assert.Contains("Site Beta", ScopeCard(html), StringComparison.Ordinal);
        Assert.Contains("href=\"/Admin/Settings\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryAdminPage_RequiresAnyAdminPolicy()
    {
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("Admin", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, e => Assert.Contains(
            e.Metadata.GetOrderedMetadata<IAuthorizeData>(), a => a.Policy == AppPolicies.RequireAnyAdmin));
    }

    // ---- /Admin/Settings (RequireGlobalAdmin) ----------------------------------------------------------------------

    [Theory]
    [InlineData(GlobalAdmin, HttpStatusCode.OK)]
    [InlineData(SiteAdminAlpha, HttpStatusCode.Forbidden)]
    [InlineData(User, HttpStatusCode.Forbidden)]
    public async Task GlobalAdminPage_IsOnlyForGlobalAdmins(string username, HttpStatusCode expected)
    {
        using var client = ClientAs(username);

        using var response = await client.GetAsync(new Uri("/Admin/Settings", UriKind.Relative));

        Assert.Equal(expected, response.StatusCode);
    }

    // ---- Navigation --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(User, false, false)]
    [InlineData(SiteAdminAlpha, true, false)]
    [InlineData(GlobalAdmin, true, true)]
    public async Task AdminMenu_IsShownPerRole(string username, bool showsMenu, bool showsGlobalEntries)
    {
        using var client = ClientAs(username);

        var html = await GetStringAsync(client, "/", HttpStatusCode.OK);

        Assert.Equal(showsMenu, html.Contains("data-testid=\"admin-menu\"", StringComparison.Ordinal));
        Assert.Equal(showsGlobalEntries, html.Contains("System settings", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProfilePage_ShowsRoles()
    {
        using var client = ClientAs(GlobalAdmin);

        var html = await GetStringAsync(client, "/Profile", HttpStatusCode.OK);

        Assert.Contains("Global admin", html, StringComparison.Ordinal);
    }

    // ---- Role sources ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task DirectoryGroupMember_IsGlobalAdmin_NonMemberIsNot()
    {
        var directory = new StubDirectoryService();
        using var host = WindowsHost(b => b.ConfigureTestServices(s => s.AddSingleton<IDirectoryService>(directory)));
        var (memberSid, memberName) = NewAccount();
        var (otherSid, otherName) = NewAccount();
        directory.SetGroups(memberSid, "Domain Users", PostgresWebApplicationFactory.GlobalAdminGroup.ToUpperInvariant());
        directory.SetGroups(otherSid, "Domain Users");

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(host, memberSid, memberName, "/Admin/Settings"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(host, otherSid, otherName, "/Admin/Settings"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(host, otherSid, otherName, "/Admin"));
    }

    [Fact]
    public async Task WithoutConfiguredGroups_MembershipOfTheFormerGlobalAdminGroupGivesNoRole()
    {
        var directory = new StubDirectoryService();
        using var host = WindowsHost(b =>
        {
            b.UseSetting("Authorization:GlobalAdminGroups:0", "");
            b.ConfigureTestServices(s => s.AddSingleton<IDirectoryService>(directory));
        });
        var (sid, name) = NewAccount();
        directory.SetGroups(sid, PostgresWebApplicationFactory.GlobalAdminGroup);

        // (The directory may still be asked: site access grants to groups exist in the shared test database, T17k.)
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(host, sid, name, "/Admin"));
    }

    [Fact]
    public async Task SiteAdminAssignment_TakesEffectAfterCacheInvalidation()
    {
        using var host = WindowsHost();
        var (sid, name) = NewAccount();
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(host, sid, name, "/Admin")); // provisions + caches

        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var user = await db.Users.SingleAsync(u => u.ObjectSid == sid);
            var alpha = await db.Sites.SingleAsync(s => s.Code == "ALPHA");
            db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteAdmin(user.Id, alpha.Id));
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(host, sid, name, "/Admin")); // still cached
        host.Services.GetRequiredService<IMemoryCache>().Remove(UserProvisioningClaimsTransformation.CacheKey(sid));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(host, sid, name, "/Admin"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(host, sid, name, "/Admin/Settings"));
    }

    [Fact]
    public async Task BootstrapAdmin_IsIgnoredWhenAGlobalAdminIsAssigned()
    {
        // The shared database has the seeded global admin assignment.
        var (sid, name) = NewAccount();
        using var host = WindowsHost(b => b.UseSetting("Authorization:BootstrapGlobalAdmins:0", name));

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(host, sid, name, "/Admin"));
    }

    [Fact]
    public async Task BootstrapAdmin_IsGlobalAdminOnFreshInstallation_UntilAGlobalAdminIsAssigned()
    {
        var connectionString = await factory.CreateEmptyDatabaseAsync();
        var (bootSid, bootName) = NewAccount();
        var (otherSid, otherName) = NewAccount();
        using var host = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:OfficeBooking", connectionString);
            b.UseSetting("Database:SeedDevData", "false"); // migrate only: no sites, no admins
            b.UseSetting("Authorization:BootstrapGlobalAdmins:0", bootName.ToUpperInvariant()); // case-insensitive
            b.UseTestWindowsAuthentication();
        });

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(host, bootSid, bootName, "/Admin/Settings"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(host, otherSid, otherName, "/Admin"));

        // A permanent global admin is assigned → the bootstrap entry stops working (after the cache refresh).
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OfficeBooking.Infrastructure.Persistence.AppDbContext>();
            var other = await db.Users.SingleAsync(u => u.ObjectSid == otherSid);
            db.UserRoleAssignments.Add(UserRoleAssignment.GrantGlobalAdmin(other.Id));
            await db.SaveChangesAsync();
        }

        var cache = host.Services.GetRequiredService<IMemoryCache>();
        cache.Remove(UserProvisioningClaimsTransformation.CacheKey(bootSid));
        cache.Remove(UserProvisioningClaimsTransformation.CacheKey(otherSid));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(host, bootSid, bootName, "/Admin"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(host, otherSid, otherName, "/Admin/Settings"));
    }

    [Fact]
    public async Task DeactivatedSiteAdmin_IsForbidden()
    {
        string username;
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var user = TestData.AddUser(db);
            var alpha = await db.Sites.SingleAsync(s => s.Code == "ALPHA");
            db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteAdmin(user.Id, alpha.Id));
            user.Deactivate(TestData.Now);
            await db.SaveChangesAsync();
            username = user.DomainUsername;
        }

        using var client = ClientAs(username);
        using var response = await client.GetAsync(new Uri("/Admin", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---- SiteAdminRequirement (resource-based) -----------------------------------------------------------------------

    [Fact]
    public async Task SiteAdminRequirement_AllowsOwnSiteAndGlobalAdmin_ForbidsOthers()
    {
        var alpha = Guid.CreateVersion7();
        var beta = Guid.CreateVersion7();
        var authorization = factory.Services.GetRequiredService<IAuthorizationService>();

        async Task<bool> Can(ClaimsPrincipal principal, Guid siteId) =>
            (await authorization.AuthorizeAsync(principal, new SiteResource(siteId), SiteAdminRequirement.Instance)).Succeeded;

        var siteAdmin = Principal((AppClaimTypes.Role, AppRoles.SiteAdmin), (AppClaimTypes.AdminSite, alpha.ToString()));
        var globalAdmin = Principal((AppClaimTypes.Role, AppRoles.GlobalAdmin));
        var user = Principal();
        var unprovisionedWithForgedClaims = Principal(withUserId: false, (AppClaimTypes.Role, AppRoles.GlobalAdmin));

        Assert.True(await Can(siteAdmin, alpha));
        Assert.False(await Can(siteAdmin, beta));
        Assert.True(await Can(globalAdmin, beta));
        Assert.False(await Can(globalAdmin, Guid.Empty));
        Assert.False(await Can(user, alpha));
        Assert.False(await Can(unprovisionedWithForgedClaims, alpha));
    }

    [Fact]
    public async Task SignIn_AddsSiteClaimsForAssignedSitesOnly()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var alpha = await db.Sites.SingleAsync(s => s.Code == "ALPHA");
        var beta = await db.Sites.SingleAsync(s => s.Code == "BETA");
        var transformation = factory.Services.GetServices<Microsoft.AspNetCore.Authentication.IClaimsTransformation>()
            .OfType<UserProvisioningClaimsTransformation>().Single();
        var account = FakeDirectoryAccounts.All.Single(a => a.Name == "test.siteadmin.alpha");
        var windows = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, account.DomainUsername), new Claim(ClaimTypes.PrimarySid, account.ObjectSid)], "Negotiate"));

        var principal = await transformation.TransformAsync(windows);
        var accessScope = new ClaimsAccessScope(principal);

        Assert.False(accessScope.IsGlobalAdmin);
        Assert.True(accessScope.CanAdministerSite(alpha.Id));
        Assert.False(accessScope.CanAdministerSite(beta.Id));
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------

    private HttpClient ClientAs(string username)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(DevImpersonationDefaults.HeaderName, username);
        return client;
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WindowsHost(Action<IWebHostBuilder>? configure = null) =>
        factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Database:MigrateAtStartup", "false");
            b.UseSetting("Database:SeedDevData", "false");
            b.UseTestWindowsAuthentication();
            configure?.Invoke(b);
        });

    private static async Task<HttpStatusCode> StatusAsync(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string sid, string name, string path)
    {
        using var client = host.CreateClient();
        client.SignInAs(sid, name);
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        return response.StatusCode;
    }

    private static (string Sid, string Name) NewAccount() =>
        (TestAuthentication.NewSid(), $"DOMAIN\\test.acct{TestData.UniqueSuffix().ToLowerInvariant()}");

    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) => Principal(true, claims);

    private static ClaimsPrincipal Principal(bool withUserId, params (string Type, string Value)[] claims)
    {
        var all = claims.Select(c => new Claim(c.Type, c.Value)).ToList();
        if (withUserId)
        {
            all.Add(new Claim(AppClaimTypes.UserId, Guid.CreateVersion7().ToString()));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(all, AppClaimTypes.AuthenticationType));
    }

    private static string ScopeCard(string html)
    {
        var start = html.IndexOf("data-testid=\"admin-scope\"", StringComparison.Ordinal);
        Assert.True(start >= 0, "scope card missing");
        return html[start..];
    }

    private static async Task<string> GetStringAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"GET {path}: expected {expected}, got {response.StatusCode}");
        return body;
    }
}
