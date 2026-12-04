using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Security;

/// <summary>
/// Endpoint inventory (pentest T36b, PENTEST.md §5.1): every routed endpoint with its HTTP verbs/page handlers, the
/// authorization policies it carries and whether it is anonymous or skips antiforgery. The assertions pin the
/// anonymous and antiforgery-exempt surfaces, so a new endpoint cannot silently widen them. Set the environment
/// variable <c>OB_ENDPOINT_INVENTORY</c> to a file path to write the inventory as Markdown (pentest input).
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class EndpointInventoryTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Anonymous by design (SECURITY.md §3) – static assets are counted separately.</summary>
    private static readonly string[] ExpectedAnonymous =
    [
        "/health",
        "/Error",
        "/status/{code:int}",
        "/templogin",
        "/branding/logo",
        "/Dev/Impersonate", // Development/Testing only (test harness); absent in Production (T36e)
    ];

    /// <summary>Error pages are re-executed for any verb, so they must not require a token.</summary>
    private static readonly string[] ExpectedAntiforgeryExempt = ["/Error", "/status/{code:int}"];

    [Fact]
    public async Task AnonymousEndpoints_AreExactlyTheExpectedOnes()
    {
        var rows = await InventoryAsync();

        var anonymous = rows.Where(r => r.Anonymous).Select(r => r.Route).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal(ExpectedAnonymous.Order(StringComparer.Ordinal), anonymous);
    }

    [Fact]
    public async Task AntiforgeryExemptPages_AreOnlyTheErrorPages()
    {
        var rows = await InventoryAsync();

        var exempt = rows.Where(r => r.AntiforgeryExempt).Select(r => r.Route).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal(ExpectedAntiforgeryExempt.Order(StringComparer.Ordinal), exempt);
    }

    [Fact]
    public async Task EveryAdminEndpoint_HasTheAnyAdminPolicy()
    {
        var rows = await InventoryAsync();

        var admin = rows.Where(r => r.Route.StartsWith("/Admin", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(admin);
        Assert.All(admin, r => Assert.Contains("RequireAnyAdmin", r.Policies));
    }

    [Fact]
    public async Task Inventory_IsWrittenWhenRequested()
    {
        var rows = await InventoryAsync();
        Assert.NotEmpty(rows);

        var path = Environment.GetEnvironmentVariable("OB_ENDPOINT_INVENTORY");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine("| Route | Kind | Verbs / handlers | Policies | Anonymous | Antiforgery exempt | Size limit |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var r in rows.OrderBy(r => r.Route, StringComparer.Ordinal))
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"| `{r.Route}` | {r.Kind} | {string.Join(", ", r.Handlers)} | {string.Join(", ", r.Policies)} | ");
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"{(r.Anonymous ? "yes" : "")} | {(r.AntiforgeryExempt ? "yes" : "")} | {r.SizeLimit} |");
        }

        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Static asset endpoints (anonymous): {StaticAssetCount()}");
        await File.WriteAllTextAsync(path, sb.ToString());
    }

    private sealed record Row(
        string Route, string Kind, IReadOnlyList<string> Handlers, IReadOnlyList<string> Policies, bool Anonymous,
        bool AntiforgeryExempt, string SizeLimit);

    private IEnumerable<RouteEndpoint> RoutedEndpoints() =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => !IsStaticAsset(e));

    private int StaticAssetCount() =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Count(IsStaticAsset);

    private static bool IsStaticAsset(Endpoint e) =>
        e.Metadata.Any(m => m.GetType().Name.StartsWith("StaticAsset", StringComparison.Ordinal));

    private async Task<List<Row>> InventoryAsync()
    {
        var loader = factory.Services.GetRequiredService<PageLoader>();
        var rows = new List<Row>();
        foreach (var endpoint in RoutedEndpoints())
        {
            var route = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');
            var page = endpoint.Metadata.GetMetadata<PageActionDescriptor>();
            if (page is not null)
            {
                // The compiled descriptor carries the page model's attributes and its handler methods.
                var compiled = await loader.LoadAsync(page, endpoint.Metadata);
                var metadata = compiled.Endpoint?.Metadata ?? endpoint.Metadata;
                var handlers = compiled.HandlerMethods
                    .Select(h => h.HttpMethod + (string.IsNullOrEmpty(h.Name) ? string.Empty : "?handler=" + h.Name))
                    .Order(StringComparer.Ordinal)
                    .ToList();
                rows.Add(ToRow(route, "page", handlers, metadata));
            }
            else
            {
                var verbs = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.ToList() ?? ["*"];
                rows.Add(ToRow(route, "endpoint", verbs, endpoint.Metadata));
            }
        }

        return rows;
    }

    private static Row ToRow(string route, string kind, IReadOnlyList<string> handlers, EndpointMetadataCollection metadata)
    {
        var anonymous = metadata.GetMetadata<IAllowAnonymous>() is not null;
        var policies = metadata.GetOrderedMetadata<IAuthorizeData>()
            .Select(a => a.Policy ?? "(default)")
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (policies.Count == 0 && !anonymous)
        {
            policies.Add("(fallback: provisioned user)");
        }

        var antiforgery = metadata.GetMetadata<IAntiforgeryMetadata>();
        var exempt = metadata.OfType<IgnoreAntiforgeryTokenAttribute>().Any()
            || antiforgery is { RequiresValidation: false };
        var sizeLimit = metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize?.ToString(CultureInfo.InvariantCulture)
            ?? string.Empty;
        return new Row(route, kind, handlers, policies, anonymous, exempt, sizeLimit);
    }
}
