using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OfficeBooking.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace OfficeBooking.E2E.Tests.Fixtures;

/// <summary>
/// Runs the real app on Kestrel (HTTPS, random loopback port) in the <c>Testing</c> environment against a throw-away
/// PostgreSQL container, and starts one browser for the whole run. Startup applies the migrations and seeds the
/// fictional dev data (Site Alpha/Beta, <c>DOMAIN\test.*</c>), exactly like Development. Users are picked per browser
/// context with the DevImpersonation header (<see cref="NewSessionAsync"/>).
/// </summary>
public sealed class E2EAppFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("officebooking_e2e")
        .Build();

    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), "officebooking-e2e", Guid.NewGuid().ToString("N"));
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    /// <summary>Root URL of the running app, e.g. <c>https://127.0.0.1:53124</c> (no trailing slash).</summary>
    public string BaseUrl { get; private set; } = string.Empty;

    public IBrowser Browser => _browser ?? throw new InvalidOperationException("The browser has not been started.");

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        // Real HTTP server instead of TestServer, so a browser can connect. HTTPS because the antiforgery cookie is
        // Secure outside Development (T22). Self-signed certificate created per run – the browser ignores the errors.
        using var certificate = CreateLocalhostCertificate();
        var pfx = certificate.Export(X509ContentType.Pfx);
        UseKestrel(options => options.Listen(IPAddress.Loopback, 0,
            listen => listen.UseHttps(X509CertificateLoader.LoadPkcs12(pfx, null))));
        StartServer();

        var addresses = Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        BaseUrl = addresses.Single().TrimEnd('/');

        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(E2ESettings.LaunchOptions());
    }

    /// <summary>
    /// A new browser context (own cookies) signed in as <paramref name="user"/> through DevImpersonation, with a page
    /// that records console errors. Desktop size by default; pass <see cref="E2ESettings.Mobile"/> for a phone.
    /// </summary>
    public async Task<BrowserSession> NewSessionAsync(string user, ViewportSize? viewport = null)
    {
        var context = await Browser.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = BaseUrl,
            IgnoreHTTPSErrors = true,
            ViewportSize = viewport ?? E2ESettings.Desktop,
            Locale = "en-US",
            ExtraHTTPHeaders = new Dictionary<string, string> { [DevImpersonationHeader] = user },
        });
        context.SetDefaultTimeout(E2ESettings.TimeoutMs);
        context.SetDefaultNavigationTimeout(E2ESettings.TimeoutMs);
        return await BrowserSession.StartAsync(context);
    }

    /// <summary>Creates a scope with a fresh <see cref="AppDbContext"/> (arrange data / check results). Dispose the scope.</summary>
    public AsyncServiceScope CreateDbScope(out AppDbContext db)
    {
        var scope = Services.CreateAsyncScope();
        db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return scope;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort – the log file may still be open.
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        // CSS/JS/vendored libs: outside Development MapStaticAssets only knows the published files – serve the build
        // output's static web assets (wwwroot + libs) like `dotnet run` does in Development.
        builder.UseStaticWebAssets();
        builder.UseSetting("ConnectionStrings:OfficeBooking", _postgres.GetConnectionString());
        builder.UseSetting("Database:MigrateAtStartup", "true");
        builder.UseSetting("Database:SeedDevData", "true");
        builder.UseSetting("DevImpersonation:Enabled", "true");
        builder.UseSetting("DevImpersonation:DefaultUser", Users.User1);
        builder.UseSetting("Directory:Provider", "Fake");
        builder.UseSetting("Retention:Enabled", "false");
        builder.UseSetting("Authorization:GlobalAdminGroups:0", "OB-GlobalAdmins");
        builder.UseSetting("SystemLogs:Period", "00:00:00.200");
        builder.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Serilog:WriteTo:File:Args:path"] = Path.Combine(_logDirectory, "officebooking-.log"),
        }));
    }

    private static X509Certificate2 CreateLocalhostCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private const string DevImpersonationHeader = "X-Dev-Impersonate";
}

/// <summary>Seeded fictional accounts (DevDataSeeder) used by the E2E tests.</summary>
public static class Users
{
    public const string User1 = "DOMAIN\\test.user1";
    public const string SiteAdminAlpha = "DOMAIN\\test.siteadmin.alpha";
    public const string GlobalAdmin = "DOMAIN\\test.globaladmin";
}

[CollectionDefinition(Name)]
public sealed class E2ECollection : ICollectionFixture<E2EAppFactory>
{
    public const string Name = "E2E";
}
