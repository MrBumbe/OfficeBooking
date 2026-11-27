using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Infrastructure.Security.Directory;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Windows authentication, dev impersonation and its production guard, first-sign-in provisioning (T06).</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public partial class AuthenticationTests(PostgresWebApplicationFactory factory)
{
    private static readonly FakeDirectoryAccount NewHire = FakeDirectoryAccounts.All.Single(a => a.Name == "test.newhire");

    [Fact]
    public async Task DefaultImpersonatedUser_SeesDisplayNameAndRedBanner()
    {
        using var client = factory.CreateClient();

        var html = await GetStringAsync(client, "/", HttpStatusCode.OK);

        Assert.Equal("Test User One", DisplayName(html));
        Assert.Contains("data-testid=\"impersonation-banner\"", html, StringComparison.Ordinal);
        Assert.Contains("DOMAIN\\test.user1", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/Profile\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImpersonationHeader_SwitchesUser()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(DevImpersonationDefaults.HeaderName, "domain\\TEST.SITEADMIN.ALPHA"); // case-insensitive

        var html = await GetStringAsync(client, "/", HttpStatusCode.OK);

        Assert.Equal("Test Site Admin Alpha", DisplayName(html));
    }

    [Fact]
    public async Task ImpersonatingUnknownUser_Returns401()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(DevImpersonationDefaults.HeaderName, "DOMAIN\\nobody.here");

        using var response = await client.GetAsync(new Uri("/", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task WithoutUser_PagesChallengeWithNegotiate_ButHealthAndAssetsAreAnonymous()
    {
        using var anonymous = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseSetting("DevImpersonation:DefaultUser", "");
        });
        using var client = anonymous.CreateClient();

        using var page = await client.GetAsync(new Uri("/MyBookings", UriKind.Relative));
        var body = await page.Content.ReadAsStringAsync();
        using var health = await client.GetAsync(new Uri("/health", UriKind.Relative));
        using var css = await client.GetAsync(new Uri("/lib/bootstrap/dist/css/bootstrap.min.css", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);
        Assert.Contains(page.Headers.WwwAuthenticate, h => h.Scheme == "Negotiate");
        Assert.Contains("Sign-in required", body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
    }

    [Fact]
    public async Task DeactivatedUser_IsForbidden()
    {
        string username;
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var user = TestData.AddUser(db);
            user.Deactivate(TestData.Now);
            await db.SaveChangesAsync();
            username = user.DomainUsername;
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(DevImpersonationDefaults.HeaderName, username);
        using var response = await client.GetAsync(new Uri("/", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("Access denied", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void ImpersonationEnabledOutsideDevelopmentOrTesting_RefusesToStart(string environment)
    {
        using var guarded = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseEnvironment(environment);
            b.UseSetting("Directory:Provider", "ActiveDirectory");
            b.UseSetting("DevImpersonation:Enabled", "true");
        });

        var ex = Assert.Throws<InvalidOperationException>(() => guarded.CreateClient());

        Assert.Contains("DevImpersonation:Enabled", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FakeDirectoryInProduction_RefusesToStart()
    {
        using var guarded = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseEnvironment("Production");
            b.UseSetting("DevImpersonation:Enabled", "false");
            b.UseSetting("Directory:Provider", "Fake");
        });

        var ex = Assert.Throws<InvalidOperationException>(() => guarded.CreateClient());

        Assert.Contains("Directory:Provider", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_IgnoresImpersonationHeaderAndCookie()
    {
        using var production = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseEnvironment("Production");
            b.UseSetting("Directory:Provider", "ActiveDirectory");
            b.UseSetting("DevImpersonation:Enabled", "false");
        });
        using var client = production.CreateClient();
        client.DefaultRequestHeaders.Add(DevImpersonationDefaults.HeaderName, "DOMAIN\\test.globaladmin");
        client.DefaultRequestHeaders.Add("Cookie", $"{DevImpersonationDefaults.CookieName}=DOMAIN%5Ctest.globaladmin");

        using var page = await client.GetAsync(new Uri("/", UriKind.Relative));
        using var switcher = await client.GetAsync(new Uri("/Dev/Impersonate", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, switcher.StatusCode);
    }

    [Fact]
    public async Task FirstSignIn_ProvisionsUserFromDirectory()
    {
        using var windows = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseTestWindowsAuthentication();
        });
        using var client = windows.CreateClient();
        // test.newhire is in the fake directory but not seeded (fresh container per test run).
        client.SignInAs(NewHire.ObjectSid, NewHire.DomainUsername);

        var html = await GetStringAsync(client, "/Profile", HttpStatusCode.OK);

        Assert.Equal("Test New Hire", DisplayName(html));
        Assert.Contains("test.newhire@company.example", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"impersonation-banner\"", html, StringComparison.Ordinal);
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = await db.Users.SingleAsync(u => u.ObjectSid == NewHire.ObjectSid);
        Assert.Equal("Site Beta", user.AdOffice);
        Assert.True(user.IsActive);
    }

    [Fact]
    public async Task FirstSignIn_OfAccountUnknownToDirectory_UsesPrincipalName()
    {
        using var windows = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseTestWindowsAuthentication();
        });
        using var client = windows.CreateClient();
        var sid = TestAuthentication.NewSid();
        var name = $"DOMAIN\\test.local{TestData.UniqueSuffix().ToLowerInvariant()}";
        client.SignInAs(sid, name);

        var html = await GetStringAsync(client, "/Profile", HttpStatusCode.OK);

        Assert.Equal(name, DisplayName(html));
        Assert.Contains("Not available", html, StringComparison.Ordinal); // e-mail
        Assert.Contains("data-testid=\"profile-site\"", html, StringComparison.Ordinal); // home site row (sites they reach, T17k)
    }

    [Fact]
    public async Task ConcurrentFirstRequests_OnTwoServers_CreateExactlyOneUser()
    {
        // Two hosts = two servers with separate caches: in-process locking cannot help, the DB unique index + retry must.
        using var serverA = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseTestWindowsAuthentication();
        });
        using var serverB = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseTestWindowsAuthentication();
        });
        var sid = TestAuthentication.NewSid();
        var name = $"DOMAIN\\test.race{TestData.UniqueSuffix().ToLowerInvariant()}";
        using var clientA = serverA.CreateClient();
        using var clientB = serverB.CreateClient();
        clientA.SignInAs(sid, name);
        clientB.SignInAs(sid, name);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(i => (i % 2 == 0 ? clientA : clientB).GetAsync(new Uri("/", UriKind.Relative))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        foreach (var r in responses)
        {
            r.Dispose();
        }

        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        Assert.Equal(1, await db.Users.CountAsync(u => u.ObjectSid == sid));
    }

    [Fact]
    public async Task ProfilePage_ShowsUsernameDisplayNameEmailAndSite()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(DevImpersonationDefaults.HeaderName, "DOMAIN\\test.user3");

        var html = await GetStringAsync(client, "/Profile", HttpStatusCode.OK);

        Assert.Contains("data-testid=\"profile-username\"><code>DOMAIN\\test.user3</code>", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"profile-display-name\">Test User Three<", html, StringComparison.Ordinal);
        Assert.Contains("test.user3@company.example", html, StringComparison.Ordinal);
        // test.user3 reaches Site Beta (staff group) and the test sites granted to "Domain Users": Beta is the home site.
        Assert.Matches(@"<option value=""[0-9a-f-]+"" selected=""selected"">Site Beta</option>", html);
    }

    [Fact]
    public async Task UserSwitcher_SetsCookieAndCanBeReset()
    {
        using var client = factory.CreateClient();
        var switcher = await GetStringAsync(client, "/Dev/Impersonate", HttpStatusCode.OK);
        Assert.Contains("DOMAIN\\test.globaladmin", switcher, StringComparison.Ordinal);

        var afterSelect = await PostAsync(client, "/Dev/Impersonate?handler=Select", switcher, ("username", "DOMAIN\\test.globaladmin"));
        Assert.Equal("Test Global Admin", DisplayName(afterSelect));

        var switcherAsAdmin = await GetStringAsync(client, "/Dev/Impersonate", HttpStatusCode.OK);
        var afterClear = await PostAsync(client, "/Dev/Impersonate?handler=Clear", switcherAsAdmin);
        Assert.Equal("Test User One", DisplayName(afterClear)); // back to DefaultUser
    }

    [Fact]
    public async Task UserSwitcher_RejectsUnknownUser()
    {
        using var client = factory.CreateClient();
        var switcher = await GetStringAsync(client, "/Dev/Impersonate", HttpStatusCode.OK);

        var after = await PostAsync(client, "/Dev/Impersonate?handler=Select", switcher, ("username", "DOMAIN\\nobody.here"));

        Assert.Contains("Unknown or inactive user.", after, StringComparison.Ordinal);
        Assert.Equal("Test User One", DisplayName(await GetStringAsync(client, "/", HttpStatusCode.OK)));
    }

    [Fact]
    public async Task UserSwitcher_IsNotFoundWhenImpersonationDisabled()
    {
        using var disabled = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseSetting("DevImpersonation:Enabled", "false");
        });
        using var client = disabled.CreateClient();

        using var response = await client.GetAsync(new Uri("/Dev/Impersonate", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static void NoDatabaseInit(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:MigrateAtStartup", "false");
        builder.UseSetting("Database:SeedDevData", "false");
    }

    private static string DisplayName(string html)
    {
        var match = UserDisplayName().Match(html);
        Assert.True(match.Success, "user display name missing in navbar");
        return WebUtility.HtmlDecode(match.Groups["name"].Value);
    }

    private static async Task<string> GetStringAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"GET {path}: expected {expected}, got {response.StatusCode}");
        return body;
    }

    private static async Task<string> PostAsync(HttpClient client, string path, string formHtml, params (string Key, string Value)[] fields)
    {
        var token = AntiforgeryToken().Match(formHtml).Groups["token"].Value;
        Assert.False(string.IsNullOrEmpty(token), "antiforgery token missing");
        var values = fields.ToDictionary(f => f.Key, f => f.Value);
        values["__RequestVerificationToken"] = token;
        using var content = new FormUrlEncodedContent(values);
        using var response = await client.PostAsync(new Uri(path, UriKind.Relative), content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // after following the PRG redirect
        return await response.Content.ReadAsStringAsync();
    }

    [GeneratedRegex("""data-testid="user-display-name">(?<name>[^<]*)<""")]
    private static partial Regex UserDisplayName();

    [GeneratedRegex("""name="__RequestVerificationToken" type="hidden" value="(?<token>[^"]+)""")]
    private static partial Regex AntiforgeryToken();
}
