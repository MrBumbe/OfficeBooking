using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Domain.Common;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Temporary demo login for the external PoC test (T17c, ADR-023, ADR-044).</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public sealed partial class DemoLoginTests(PostgresWebApplicationFactory factory)
{
    private const string DemoHost = "demo.officebooking.example";
    private const string Username = "demo.tester";
    private const string Password = "correct-horse-battery-staple-42";
    private const string Sid = "S-1-5-21-4000000000-4000000001-4000000002-1001";

    // Minimum iterations keep the tests fast; the format is the production one.
    private static readonly string PasswordHash = DemoLoginPasswordHasher.Hash(Password, DemoLoginOptions.MinimumIterations);

    [Fact]
    public async Task UnauthenticatedRequestOnDemoHost_RedirectsToLogin_WithoutNegotiateChallenge()
    {
        using var host = DemoHostFactory();
        using var client = Client(host);

        using var response = await client.GetAsync(new Uri("/MyBookings", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("https://" + DemoHost + "/templogin?ReturnUrl=%2FMyBookings", response.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(response.Headers.WwwAuthenticate, h => h.Scheme == "Negotiate");
    }

    [Fact]
    public async Task ValidPassword_SignsIn_ShowsBanner_AndProvisionsDemoUserWithConfiguredName()
    {
        using var host = DemoHostFactory();
        using var client = Client(host);

        var result = await LoginAsync(client, Username, Password, returnUrl: "/MyBookings");

        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        Assert.Equal("/MyBookings", result.Headers.Location!.OriginalString);
        var cookie = Assert.Single(result.Headers.GetValues("Set-Cookie"), c => c.StartsWith(DemoLoginDefaults.CookieName + "=", StringComparison.Ordinal));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);

        var html = await GetOkAsync(client, "/MyBookings");
        Assert.Contains("data-testid=\"demo-banner\"", html, StringComparison.Ordinal);
        Assert.Contains("DEMO\\demo.tester", html, StringComparison.Ordinal);
        Assert.Contains(">Demo Tester<", html, StringComparison.Ordinal);
        Assert.DoesNotContain("impersonation-banner", html, StringComparison.Ordinal);

        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.ObjectSid == Sid);
            Assert.Equal("DEMO\\demo.tester", user.DomainUsername);
            Assert.Equal("Demo Tester", user.DisplayName);
        }
    }

    [Fact]
    public async Task DemoUser_WithoutRole_IsForbiddenInAdmin()
    {
        using var host = DemoHostFactory();
        using var client = Client(host);
        await LoginAsync(client, Username, Password);

        using var admin = await client.GetAsync(new Uri("/Admin", UriKind.Relative));
        using var home = await client.GetAsync(new Uri("/", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Forbidden, admin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
    }

    [Theory]
    [InlineData(Username, "wrong-password")]
    [InlineData("DEMO.TESTER", "Correct-horse-battery-staple-42")] // username case-insensitive, password not
    [InlineData("nobody", Password)]
    [InlineData(Username, "")]
    public async Task InvalidCredentials_ShowErrorAndSetNoCookie(string username, string password)
    {
        using var host = DemoHostFactory();
        using var client = Client(host);

        var result = await LoginAsync(client, username, password);
        var html = await result.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.False(result.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith(DemoLoginDefaults.CookieName + "=", StringComparison.Ordinal)));
        Assert.Contains(string.IsNullOrEmpty(password) ? "The Password field is required." : "Invalid username or password.", html, StringComparison.Ordinal);
        using var page = await client.GetAsync(new Uri("/", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
    }

    [Fact]
    public async Task UsernameIsCaseInsensitive()
    {
        using var host = DemoHostFactory();
        using var client = Client(host);

        var result = await LoginAsync(client, "  Demo.Tester ", Password);

        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        Assert.Equal("/", result.Headers.Location!.OriginalString);
    }

    /// <summary>PT-010: a username with CR/LF cannot write a fake entry into the text log.</summary>
    [Fact]
    public async Task FailedLogin_WithLineBreakInUsername_LogsOneEscapedLine()
    {
        var logDirectory = Path.Combine(factory.LogDirectory, "demo-forging-" + Guid.NewGuid().ToString("N"));
        using var host = DemoHostFactory(b => b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Serilog:WriteTo:File:Args:path"] = Path.Combine(logDirectory, "officebooking-.log"),
        })));
        using var client = Client(host);

        var result = await LoginAsync(client, "pt.nobody\r\nFORGED | INF | DOMAIN\\test.globaladmin", "wrong");
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        await host.DisposeAsync(); // flushes the file sink

        var lines = Directory.GetFiles(logDirectory, "*.log").SelectMany(File.ReadAllLines).ToList();
        Assert.Contains(lines, l => l.Contains("Demo login failed for pt.nobody\\r\\nFORGED | INF |", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("FORGED", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/templogin")]
    public async Task UnsafeReturnUrl_RedirectsHome(string returnUrl)
    {
        using var host = DemoHostFactory();
        using var client = Client(host);

        var result = await LoginAsync(client, Username, Password, returnUrl);

        Assert.Equal("/", result.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task LoginPage_OnOtherHost_IsNotFound_AndWindowsAuthIsUnchanged()
    {
        using var host = DemoHostFactory(b => b.UseSetting("DevImpersonation:DefaultUser", ""));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost/") });

        using var login = await client.GetAsync(new Uri("/templogin", UriKind.Relative));
        using var page = await client.GetAsync(new Uri("/MyBookings", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, login.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);
        Assert.Contains(page.Headers.WwwAuthenticate, h => h.Scheme == "Negotiate");
    }

    [Fact]
    public async Task InternalHost_KeepsWindowsUser_AndIgnoresDemoCookie()
    {
        using var host = DemoHostFactory();
        using var demo = Client(host);
        var login = await LoginAsync(demo, Username, Password);
        var cookie = login.Headers.GetValues("Set-Cookie").First(c => c.StartsWith(DemoLoginDefaults.CookieName + "=", StringComparison.Ordinal)).Split(';')[0];

        using var internalClient = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost/") });
        internalClient.DefaultRequestHeaders.Add("Cookie", cookie);
        var html = await internalClient.GetStringAsync(new Uri("/", UriKind.Relative));

        Assert.Contains(">Test User One<", html, StringComparison.Ordinal); // impersonated DefaultUser, not the demo account
        Assert.DoesNotContain("demo-banner", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Disabled_LoginPageIsNotFound_EvenOnDemoHost()
    {
        using var host = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseSetting("DevImpersonation:DefaultUser", "");
        });
        using var client = Client(host);

        using var login = await client.GetAsync(new Uri("/templogin", UriKind.Relative));
        using var page = await client.GetAsync(new Uri("/", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, login.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);
    }

    [Fact]
    public async Task Expired_ShowsEndedNotice()
    {
        using var host = DemoHostFactory(b => b.UseSetting("DemoLogin:ExpiresAt", "2020-01-01T00:00:00Z"));
        using var client = Client(host);

        var page = await GetOkAsync(client, "/templogin");

        Assert.Contains("data-testid=\"demo-ended\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("demo-login-form", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Expired_RejectsValidPassword()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        using var host = DemoHostFactory(b => b.ConfigureTestServices(s => s.AddSingleton<IClock>(clock)));
        using var client = Client(host);
        var page = await GetOkAsync(client, "/templogin"); // form rendered while still open

        clock.UtcNow = clock.UtcNow.AddDays(2);
        var result = await PostLoginAsync(client, page, Username, Password, null);
        var html = await result.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Contains("data-testid=\"demo-ended\"", html, StringComparison.Ordinal);
        Assert.False(result.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith(DemoLoginDefaults.CookieName + "=", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SessionEnds_WhenDemoPeriodExpires()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        using var host = DemoHostFactory(b => b.ConfigureTestServices(s => s.AddSingleton<IClock>(clock)));
        using var client = Client(host);
        await LoginAsync(client, Username, Password);
        using (var before = await client.GetAsync(new Uri("/", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        clock.UtcNow = clock.UtcNow.AddDays(2); // past ExpiresAt
        using var after = await client.GetAsync(new Uri("/", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.Contains("/templogin", after.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Logout_EndsSession()
    {
        using var host = DemoHostFactory();
        using var client = Client(host);
        await LoginAsync(client, Username, Password);
        var home = await GetOkAsync(client, "/");

        var token = AntiforgeryToken().Match(home).Groups["token"].Value;
        using var content = new FormUrlEncodedContent([new("__RequestVerificationToken", token)]);
        using var logout = await client.PostAsync(new Uri("/templogin?handler=Logout", UriKind.Relative), content);
        using var after = await client.GetAsync(new Uri("/", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
    }

    [Fact]
    public async Task LoginPost_WithoutAntiforgeryToken_IsRejected()
    {
        using var host = DemoHostFactory();
        using var client = Client(host);

        using var content = new FormUrlEncodedContent([new("Input.Username", Username), new("Input.Password", Password)]);
        using var response = await client.PostAsync(new Uri("/templogin", UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TooManyLoginPosts_AreRateLimited()
    {
        using var host = DemoHostFactory(b => b.UseSetting("DemoLogin:LoginAttemptsPerWindow", "2"));
        using var client = Client(host);
        var page = await GetOkAsync(client, "/templogin");

        var first = await PostLoginAsync(client, page, Username, "wrong-1", null);
        var second = await PostLoginAsync(client, page, Username, "wrong-2", null);
        var third = await PostLoginAsync(client, page, Username, Password, null);
        using var get = await client.GetAsync(new Uri("/templogin", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode); // the form itself is not limited
    }

    [Fact]
    public async Task RateLimit_FromNonLoopbackClient_IgnoresSpoofedForwardedFor()
    {
        // Only the loopback tunnel client is a trusted proxy (T36e): a direct client cannot pick its own partition.
        using var host = DemoHostFactory(b => LimitTo2From(b, IPAddress.Parse("203.0.113.50")));
        using var client = Client(host);
        var page = await GetOkAsync(client, "/templogin");

        var statuses = new List<HttpStatusCode>();
        for (var i = 1; i <= 3; i++)
        {
            using var response = await PostWrongLoginAsync(client, page, forwardedFor: $"198.51.100.{i}");
            statuses.Add(response.StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
    }

    [Fact]
    public async Task RateLimit_BehindLoopbackProxy_UsesTheAddressTheProxyAppended()
    {
        // Cloudflare appends the visitor address; spoofed entries to its left must not open new partitions.
        using var host = DemoHostFactory(b => LimitTo2From(b, IPAddress.Loopback));
        using var client = Client(host);
        var page = await GetOkAsync(client, "/templogin");

        var statuses = new List<HttpStatusCode>();
        for (var i = 1; i <= 3; i++)
        {
            using var response = await PostWrongLoginAsync(client, page, forwardedFor: $"198.51.100.{i}, 203.0.113.7");
            statuses.Add(response.StatusCode);
        }

        using var otherVisitor = await PostWrongLoginAsync(client, page, forwardedFor: "203.0.113.8");

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
        Assert.Equal(HttpStatusCode.OK, otherVisitor.StatusCode);
    }

    // NTLM NEGOTIATE_MESSAGE (type 1) without credentials – enough for a Negotiate handler to answer with a challenge
    // that names the computer and domain (pentest PT-015).
    private const string NtlmType1 = "TlRMTVNTUAABAAAAB4IIogAAAAAAAAAAAAAAAAAAAAAKAGFKAAAADw==";

    [Theory]
    [InlineData("Negotiate " + NtlmType1)]
    [InlineData("NTLM " + NtlmType1)]
    [InlineData("negotiate YIIBhwYGKwYBBQUCoA==")] // malformed SPNEGO token (PT-016 on Kestrel)
    [InlineData("Kerberos abc")]
    public async Task WindowsAuthHeaderOnDemoHost_IsRejected_WithoutChallenge(string authorization)
    {
        using var host = DemoHostFactory();
        using var client = Client(host);

        using var response = await SendWithAuthorizationAsync(client, "/MyBookings", authorization);
        using var next = await client.GetAsync(new Uri("/MyBookings", UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
        Assert.Equal(HttpStatusCode.Redirect, next.StatusCode); // no state left behind
    }

    [Fact]
    public async Task OtherAuthorizationHeaderOnDemoHost_IsIgnored()
    {
        using var host = DemoHostFactory();
        using var client = Client(host);

        using var response = await SendWithAuthorizationAsync(client, "/MyBookings", "Basic ZGVtbzpkZW1v");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
    }

    [Fact]
    public async Task DedicatedSite_WithoutServerWindowsAuth_ServesTheDemoLogin()
    {
        // IIS site with anonymous authentication only (T36h): the Negotiate handler would throw on every request there.
        using var host = DemoHostFactory(b =>
        {
            b.UseSetting(DemoLoginOptions.DedicatedSiteKey, "true");
            b.ConfigureServices(s => s.AddSingleton<IServerIntegratedAuth>(new ServerIntegratedAuth { IsEnabled = false, AuthenticationScheme = "Windows" }));
        });
        using var client = Client(host);

        using var anonymous = await client.GetAsync(new Uri("/MyBookings", UriKind.Relative));
        using var probe = await SendWithAuthorizationAsync(client, "/MyBookings", "Negotiate " + NtlmType1);
        var login = await LoginAsync(client, Username, Password, returnUrl: "/MyBookings");
        var html = await GetOkAsync(client, "/MyBookings");
        var schemes = host.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.StartsWith("https://" + DemoHost + "/templogin", anonymous.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, probe.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Contains("data-testid=\"demo-banner\"", html, StringComparison.Ordinal);
        Assert.Null(await schemes.GetSchemeAsync(NegotiateDefaults.AuthenticationScheme));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/MyBookings")]
    [InlineData("/templogin")]
    [InlineData("/Dev/Impersonate")]
    public async Task DedicatedSite_OtherHost_IsNotFound(string path)
    {
        using var host = DemoHostFactory(b => b.UseSetting(DemoLoginOptions.DedicatedSiteKey, "true"));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost/") });

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        using var health = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task DedicatedSite_WithDemoLoginDisabled_AnswersNotFoundEverywhere()
    {
        using var host = DemoHostFactory(b =>
        {
            b.UseSetting(DemoLoginOptions.DedicatedSiteKey, "true");
            b.UseSetting("DemoLogin:Enabled", "false");
        });
        using var client = Client(host);

        using var page = await client.GetAsync(new Uri("/MyBookings", UriKind.Relative));
        using var login = await client.GetAsync(new Uri("/templogin", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, login.StatusCode);
    }

    [Theory]
    [InlineData("DemoLogin:ExpiresAt", "")]
    [InlineData("DemoLogin:Hosts:0", "*")]
    [InlineData("DemoLogin:Hosts:0", "*.com")]
    [InlineData("DemoLogin:Accounts:0:PasswordHash", "plain-text")]
    [InlineData("DemoLogin:Accounts:0:Sid", "S-1-5-32-544")]
    [InlineData("DemoLogin:Accounts:0:Username", "DOMAIN\\admin")]
    public void InvalidConfiguration_RefusesToStart(string key, string value)
    {
        using var host = DemoHostFactory(b => b.UseSetting(key, value));

        var ex = Assert.ThrowsAny<Exception>(() => host.CreateClient());

        Assert.Contains("Invalid 'DemoLogin' configuration", Flatten(ex), StringComparison.Ordinal);
    }

    private WebApplicationFactory<Program> DemoHostFactory(Action<IWebHostBuilder>? configure = null) =>
        factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseSetting("DemoLogin:Enabled", "true");
            b.UseSetting("DemoLogin:ExpiresAt", DateTimeOffset.UtcNow.AddDays(1).ToString("O", CultureInfo.InvariantCulture));
            b.UseSetting("DemoLogin:Hosts:0", "*.officebooking.example");
            b.UseSetting("DemoLogin:Accounts:0:Username", Username);
            b.UseSetting("DemoLogin:Accounts:0:DisplayName", "Demo Tester");
            b.UseSetting("DemoLogin:Accounts:0:PasswordHash", PasswordHash);
            b.UseSetting("DemoLogin:Accounts:0:Sid", Sid);
            configure?.Invoke(b);
        });

    private static HttpClient Client(WebApplicationFactory<Program> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://" + DemoHost + "/") });

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string username, string password, string? returnUrl = null)
    {
        var page = await GetOkAsync(client, "/templogin");
        return await PostLoginAsync(client, page, username, password, returnUrl);
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string tokenSource, string username, string password, string? returnUrl)
    {
        var token = AntiforgeryToken().Match(tokenSource).Groups["token"].Value;
        Assert.False(string.IsNullOrEmpty(token), "antiforgery token missing");
        var fields = new List<KeyValuePair<string, string>>
        {
            new("Input.Username", username),
            new("Input.Password", password),
            new("__RequestVerificationToken", token),
        };
        if (returnUrl is not null)
        {
            fields.Add(new("ReturnUrl", returnUrl));
        }

        using var content = new FormUrlEncodedContent(fields);
        return await client.PostAsync(new Uri("/templogin", UriKind.Relative), content);
    }

    private static async Task<HttpResponseMessage> SendWithAuthorizationAsync(HttpClient client, string path, string authorization)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return await client.SendAsync(request);
    }

    private static void LimitTo2From(IWebHostBuilder builder, IPAddress remoteIp)
    {
        builder.UseSetting("DemoLogin:LoginAttemptsPerWindow", "2");
        builder.ConfigureServices(s => s.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter(remoteIp)));
    }

    private static async Task<HttpResponseMessage> PostWrongLoginAsync(HttpClient client, string tokenSource, string forwardedFor)
    {
        var token = AntiforgeryToken().Match(tokenSource).Groups["token"].Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/templogin", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent([new("Input.Username", Username), new("Input.Password", "wrong"), new("__RequestVerificationToken", token)]),
        };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return await client.SendAsync(request);
    }

    /// <summary>TestServer has no client address; this sets the one a real connection would have, before any app middleware.</summary>
    private sealed class RemoteIpStartupFilter(IPAddress remoteIp) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = remoteIp;
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private static async Task<string> GetOkAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path}: expected 200, got {(int)response.StatusCode}");
        return await response.Content.ReadAsStringAsync();
    }

    private static string Flatten(Exception ex) => ex.InnerException is null ? ex.Message : ex.Message + " | " + Flatten(ex.InnerException);

    private static void NoDatabaseInit(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:MigrateAtStartup", "false");
        builder.UseSetting("Database:SeedDevData", "false");
    }

    [GeneratedRegex("""name="__RequestVerificationToken" type="hidden" value="(?<token>[^"]+)""")]
    private static partial Regex AntiforgeryToken();
}
