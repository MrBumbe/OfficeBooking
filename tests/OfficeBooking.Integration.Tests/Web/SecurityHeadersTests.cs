using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>HTTP hardening (T22, ADR-057): security headers, HSTS, antiforgery cookie flags, no inline script/style.</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public partial class SecurityHeadersTests(PostgresWebApplicationFactory factory)
{
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    [Theory]
    [InlineData("/", HttpStatusCode.OK)]
    [InlineData("/Admin/Dashboard", HttpStatusCode.Forbidden)] // friendly status page
    [InlineData("/no-such-page", HttpStatusCode.NotFound)]
    [InlineData("/health", HttpStatusCode.OK)]
    public async Task Responses_CarryTheSecurityHeaders(string path, HttpStatusCode expected)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, Single(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.Equal("DENY", Single(response, "X-Frame-Options"));
        Assert.Equal("strict-origin-when-cross-origin", Single(response, "Referrer-Policy"));
        Assert.Equal(SecurityHeaders.PermissionsPolicy, Single(response, "Permissions-Policy"));
        Assert.Equal("same-origin", Single(response, "Cross-Origin-Opener-Policy"));
        Assert.Equal("same-origin", Single(response, "Cross-Origin-Resource-Policy"));
        Assert.False(response.Headers.Contains("Server"));
        Assert.False(response.Headers.Contains("X-Powered-By"));
    }

    [Fact]
    public void ContentSecurityPolicy_AllowsNoInlineCodeAndNoOtherOrigins()
    {
        var csp = SecurityHeaders.ContentSecurityPolicy;

        Assert.DoesNotContain("unsafe-", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("*", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("http", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("object-src 'none'", csp, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hsts_IsSentOverHttpsOutsideDevelopment_ForOneYear()
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/health", UriKind.Relative));
        request.Headers.Host = "booking.company.example"; // HSTS is never sent for localhost

        using var response = await client.SendAsync(request);

        Assert.Equal("max-age=31536000", Single(response, "Strict-Transport-Security"));
    }

    [Fact]
    public async Task AntiforgeryCookie_IsSecureHttpOnlyAndStrict()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/", UriKind.Relative));

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal));
        Assert.Contains("; secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("; httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("; samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Kestrel_SendsNoServerHeader()
    {
        var options = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        Assert.False(options.AddServerHeader);
    }

    [Fact]
    public void WebConfig_RemovesIisServerAndPoweredByHeaders()
    {
        var webConfig = File.ReadAllText(Path.Combine(SourceDirectory(), "web.config"));

        Assert.Contains("<requestFiltering removeServerHeader=\"true\" />", webConfig, StringComparison.Ordinal);
        Assert.Contains("<remove name=\"X-Powered-By\" />", webConfig, StringComparison.Ordinal);
    }

    /// <summary>
    /// The CSP forbids inline scripts, event handler attributes and style attributes: views must use script files and
    /// <c>data-ob-style</c> (applied by site.js). JSON data blocks (<c>type="application/json"</c>) are not executed.
    /// </summary>
    [Fact]
    public void Views_ContainNoInlineScriptStyleOrEventHandlers()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(SourceDirectory(), "Pages"), "*.cshtml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetRelativePath(SourceDirectory(), file);
            offenders.AddRange(StyleAttribute().Matches(text).Select(m => $"{name}: {m.Value.Trim()}"));
            offenders.AddRange(StyleElement().Matches(text).Select(m => $"{name}: {m.Value}"));
            offenders.AddRange(EventHandler().Matches(text).Select(m => $"{name}: {m.Value.Trim()}"));
            offenders.AddRange(ScriptTag().Matches(text)
                .Where(m => !m.Value.Contains("src=", StringComparison.Ordinal) && !m.Value.Contains("type=\"application/json\"", StringComparison.Ordinal))
                .Select(m => $"{name}: {m.Value}"));
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public async Task RenderedPages_HaveNoStyleAttributes()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        foreach (var path in new[] { "/", "/Occupancy", "/Admin/Dashboard", "/MyBookings" })
        {
            var html = await client.GetPageAsync(path);
            Assert.DoesNotMatch(StyleAttribute(), html);
        }
    }

    /// <summary>
    /// The vendored libraries are the versions wwwroot/lib/README.md lists (PT-005: kept current; the table is what
    /// dependency reviews read).
    /// </summary>
    [Theory]
    [InlineData("Bootstrap", "bootstrap/dist/js/bootstrap.bundle.min.js", "Bootstrap v")]
    [InlineData("Bootstrap Icons", "bootstrap-icons/font/bootstrap-icons.min.css", "Bootstrap Icons v")]
    [InlineData("Chart.js", "chart.js/dist/chart.umd.min.js", "Chart.js v")]
    [InlineData("jQuery", "jquery/dist/jquery.min.js", "jQuery v")]
    [InlineData("jQuery Validation", "jquery-validation/dist/jquery.validate.min.js", "jQuery Validation Plugin - v")]
    public void VendoredLibraries_MatchTheVersionsInTheReadme(string name, string file, string bannerPrefix)
    {
        var lib = Path.Combine(SourceDirectory(), "wwwroot", "lib");
        var readme = File.ReadAllText(Path.Combine(lib, "README.md"));
        var version = Regex.Match(readme, @"^\| \[" + Regex.Escape(name) + @"\]\([^)]*\) \| (?<v>[0-9.]+) \|", RegexOptions.Multiline).Groups["v"].Value;
        var banner = File.ReadAllText(Path.Combine(lib, file))[..300];

        Assert.False(string.IsNullOrEmpty(version), $"{name} not found in wwwroot/lib/README.md");
        Assert.Contains(bannerPrefix + version + " ", Regex.Replace(banner, @"\s+", " "), StringComparison.Ordinal);
    }

    private static string Single(HttpResponseMessage response, string name) =>
        string.Join(",", response.Headers.TryGetValues(name, out var values) ? values : response.Content.Headers.GetValues(name));

    private static string SourceDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "OfficeBooking.Web");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("src/OfficeBooking.Web not found above the test output folder");
    }

    [GeneratedRegex("""\sstyle\s*=""", RegexOptions.IgnoreCase)]
    private static partial Regex StyleAttribute();

    [GeneratedRegex("""<style[\s>]""", RegexOptions.IgnoreCase)]
    private static partial Regex StyleElement();

    [GeneratedRegex("""\son[a-z]+\s*=\s*["']""", RegexOptions.IgnoreCase)]
    private static partial Regex EventHandler();

    [GeneratedRegex("""<script\b[^>]*>""", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptTag();
}
