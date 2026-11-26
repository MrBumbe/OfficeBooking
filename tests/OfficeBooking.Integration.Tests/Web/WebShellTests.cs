using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Layout, navigation, vendored assets and friendly error/status pages (T05).</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public partial class WebShellTests(PostgresWebApplicationFactory factory)
{
    [Theory]
    [InlineData("/", "Book a desk")]
    [InlineData("/MyBookings", "My bookings")]
    [InlineData("/Occupancy", "Occupancy")]
    public async Task NavigationPages_RenderLayoutAndMarkCurrentSectionActive(string path, string linkText)
    {
        using var client = factory.CreateClient();

        var html = await GetStringAsync(client, path, HttpStatusCode.OK);

        var navStart = html.IndexOf("aria-label=\"Main navigation\"", StringComparison.Ordinal);
        Assert.True(navStart >= 0, "main navigation missing");
        var nav = html[navStart..html.IndexOf("</nav>", navStart, StringComparison.Ordinal)]; // pages may have their own tabs
        var activeLinks = ActiveNavLink().Matches(nav).Select(m => m.Groups["text"].Value).ToList();
        var active = Assert.Single(activeLinks);
        Assert.Contains(linkText, active, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Layout_ReferencesOnlyLocalAssets_AndTheyAreServed()
    {
        using var client = factory.CreateClient();

        var html = await GetStringAsync(client, "/", HttpStatusCode.OK);

        var assets = AssetReference().Matches(html).Select(m => m.Groups["url"].Value).ToList();
        Assert.NotEmpty(assets);
        Assert.All(assets, url => Assert.StartsWith("/", url, StringComparison.Ordinal)); // no CDN / absolute URLs
        foreach (var url in assets.Append("/lib/bootstrap-icons/font/fonts/bootstrap-icons.woff2"))
        {
            using var response = await client.GetAsync(new Uri(url, UriKind.Relative));
            Assert.True(response.IsSuccessStatusCode, $"{url} returned {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task UnknownUrl_Returns404WithFriendlyPage()
    {
        using var client = factory.CreateClient();

        var html = await GetStringAsync(client, "/this/does/not-exist", HttpStatusCode.NotFound);

        Assert.Contains("Page not found", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Main navigation\"", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(403, "Access denied")]
    [InlineData(400, "Request could not be processed")]
    [InlineData(503, "Something went wrong")]
    public async Task StatusPage_KeepsStatusCodeAndShowsFriendlyText(int code, string heading)
    {
        using var client = factory.CreateClient();

        var html = await GetStringAsync(client, $"/status/{code}", (HttpStatusCode)code);

        Assert.Contains(heading, html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StatusPage_WithNonErrorCode_Returns404()
    {
        using var client = factory.CreateClient();

        var html = await GetStringAsync(client, "/status/200", HttpStatusCode.NotFound);

        Assert.Contains("Page not found", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnhandledException_ShowsFriendlyErrorPageWithCorrelationId_AndNoDetails()
    {
        using var throwingFactory = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.ConfigureTestServices(s => s.Configure<MvcOptions>(o => o.Filters.Add(new ThrowOnRequestFilter())));
        });
        using var client = throwingFactory.CreateClient();

        var html = await GetStringAsync(client, "/?throw=1", HttpStatusCode.InternalServerError);

        Assert.Contains("Something went wrong", html, StringComparison.Ordinal);
        var correlationId = CorrelationId().Match(html);
        Assert.True(correlationId.Success, "correlation id missing");
        Assert.False(string.IsNullOrWhiteSpace(correlationId.Groups["id"].Value));
        Assert.DoesNotContain(ThrowOnRequestFilter.SecretDetail, html, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", html, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", html, StringComparison.Ordinal); // stack trace
    }

    [Fact]
    public async Task StyleGuide_IsAvailableInTesting()
    {
        using var client = factory.CreateClient();

        var html = await GetStringAsync(client, "/Dev/StyleGuide", HttpStatusCode.OK);

        Assert.Contains("Style guide", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DevPages_AreNotFoundInProduction_AndNoEnvironmentBadgeIsShown()
    {
        using var productionFactory = factory.WithWebHostBuilder(b =>
        {
            NoDatabaseInit(b);
            b.UseEnvironment("Production");
            b.UseSetting("DevImpersonation:Enabled", "false");
            b.UseSetting("Directory:Provider", "ActiveDirectory");
            b.UseTestWindowsAuthentication();
        });
        using var client = productionFactory.CreateClient();
        client.SignInAs("S-1-5-21-1000000000-2000000000-3000000000-1001", PostgresWebApplicationFactory.DefaultUser);

        var styleGuide = await GetStringAsync(client, "/Dev/StyleGuide", HttpStatusCode.NotFound);
        _ = await GetStringAsync(client, "/Dev/Throw", HttpStatusCode.NotFound); // forced-exception endpoint (T08) not mapped
        var home = await GetStringAsync(client, "/", HttpStatusCode.OK);

        Assert.DoesNotContain("Design-system reference", styleGuide, StringComparison.Ordinal);
        Assert.DoesNotContain("ob-env-badge", home, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StatusMessage_IsShownOnceAfterRedirect_AndHtmlEncoded()
    {
        using var client = factory.CreateClient();
        var form = await GetStringAsync(client, "/Dev/StyleGuide", HttpStatusCode.OK);
        var token = AntiforgeryToken().Match(form).Groups["token"].Value;
        Assert.False(string.IsNullOrEmpty(token), "antiforgery token missing");

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Level"] = "Danger",
            ["Message"] = "<script>alert(1)</script> Desk taken",
            ["__RequestVerificationToken"] = token,
        });
        using var post = await client.PostAsync(new Uri("/Dev/StyleGuide?handler=Toast", UriKind.Relative), content);
        var afterRedirect = await post.Content.ReadAsStringAsync();
        var again = await GetStringAsync(client, "/Dev/StyleGuide", HttpStatusCode.OK);

        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        Assert.Equal("/Dev/StyleGuide", post.RequestMessage?.RequestUri?.AbsolutePath); // PRG redirect followed
        Assert.Contains("ob-toast-danger", afterRedirect, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; Desk taken", afterRedirect, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)", afterRedirect, StringComparison.Ordinal);
        Assert.DoesNotContain("ob-toast-danger", again, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StatusMessagePost_WithoutAntiforgeryToken_IsRejected()
    {
        using var client = factory.CreateClient();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["Message"] = "x" });

        using var response = await client.PostAsync(new Uri("/Dev/StyleGuide?handler=Toast", UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static void NoDatabaseInit(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:MigrateAtStartup", "false");
        builder.UseSetting("Database:SeedDevData", "false");
    }

    private static async Task<string> GetStringAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"GET {path}: expected {expected}, got {response.StatusCode}");
        return body;
    }

    [GeneratedRegex("""class="nav-link active"[^>]*>(?<text>.*?)</a>""", RegexOptions.Singleline)]
    private static partial Regex ActiveNavLink();

    [GeneratedRegex("""(?:<link[^>]+href|<script[^>]+src)="(?<url>[^"]+)""")]
    private static partial Regex AssetReference();

    [GeneratedRegex("""data-testid="correlation-id">(?<id>[^<]+)<""")]
    private static partial Regex CorrelationId();

    [GeneratedRegex("""name="__RequestVerificationToken" type="hidden" value="(?<token>[^"]+)""")]
    private static partial Regex AntiforgeryToken();

    /// <summary>Simulates a bug: throws for any page except the error page when <c>?throw=1</c> is present.</summary>
    private sealed class ThrowOnRequestFilter : IResourceFilter
    {
        public const string SecretDetail = "secret-internal-detail-42";

        public void OnResourceExecuting(ResourceExecutingContext context)
        {
            var request = context.HttpContext.Request;
            if (request.Query.ContainsKey("throw") && !request.Path.StartsWithSegments("/Error", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(SecretDetail);
            }
        }

        public void OnResourceExecuted(ResourceExecutedContext context)
        {
        }
    }
}
