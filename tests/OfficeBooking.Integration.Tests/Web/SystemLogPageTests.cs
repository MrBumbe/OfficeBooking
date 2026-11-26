using System.Net;
using OfficeBooking.Domain.Logging;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// System Logs portal pages (T18): who may open them (allowed + forbidden), Site Admin scope, query-string filters,
/// paging links and the detail view with exception, stack trace and correlation-id link.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class SystemLogPageTests(PostgresWebApplicationFactory factory)
{
    private const string User = "DOMAIN\\test.user1";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    private static readonly DateTimeOffset Day = new(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task LogPages_AreForbiddenForRegularUserAndSiteManager()
    {
        var (siteId, manager) = await NewSiteWithAsync(AppRole.SiteManager);
        var log = await AddLogAsync("LOGPAGE" + TestData.UniqueSuffix(), siteId);
        using var user = new PageClient(factory, User);
        using var siteManager = new PageClient(factory, manager);

        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/Admin/Logs")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync($"/Admin/Logs/Details/{log.Id}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await siteManager.GetAsync("/Admin/Logs")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await siteManager.GetAsync($"/Admin/Logs/Details/{log.Id}")).Status);
    }

    [Fact]
    public async Task SiteAdmin_SeesOwnSiteEntriesOnly_AndCannotOpenOthers()
    {
        var token = "LOGPAGE" + TestData.UniqueSuffix();
        var (siteId, admin) = await NewSiteWithAsync(AppRole.SiteAdmin);
        var (otherSiteId, _) = await NewSiteWithAsync(AppRole.SiteAdmin);
        var own = await AddLogAsync(token + " own-entry", siteId);
        var other = await AddLogAsync(token + " other-entry", otherSiteId);
        var global = await AddLogAsync(token + " global-entry", null);
        using var client = new PageClient(factory, admin);

        var list = await client.GetPageAsync($"/Admin/Logs?q={token}");

        Assert.Contains("own-entry", list, StringComparison.Ordinal);
        Assert.DoesNotContain("other-entry", list, StringComparison.Ordinal);
        Assert.DoesNotContain("global-entry", list, StringComparison.Ordinal);
        Assert.DoesNotContain("No site (global)", list, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Admin/Logs/Details/{own.Id}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Logs/Details/{other.Id}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Logs/Details/{global.Id}")).Status);
    }

    [Fact]
    public async Task GlobalAdmin_FiltersThroughTheQueryString()
    {
        var token = "LOGPAGE" + TestData.UniqueSuffix();
        var (siteId, _) = await NewSiteWithAsync(AppRole.SiteAdmin);
        await AddLogAsync(token + " site-warning", siteId, level: "Warning", module: "Booking", username: "DOMAIN\\jane.doe");
        await AddLogAsync(token + " global-error", null, level: "Error", module: "Web");
        await AddLogAsync(token + " old-info", null, level: "Information", timestamp: Day.AddDays(-30));
        using var client = new PageClient(factory, GlobalAdmin);

        var all = await client.GetPageAsync($"/Admin/Logs?q={token}");
        var errors = await client.GetPageAsync($"/Admin/Logs?q={token}&level=Error");
        var site = await client.GetPageAsync($"/Admin/Logs?q={token}&site={siteId}");
        var noSite = await client.GetPageAsync($"/Admin/Logs?q={token}&site=none");
        var module = await client.GetPageAsync($"/Admin/Logs?q={token}&module=booking");
        var user = await client.GetPageAsync($"/Admin/Logs?q={token}&user=jane");
        var dates = await client.GetPageAsync($"/Admin/Logs?q={token}&from=2026-06-01&to=2026-06-30");
        var badDates = await client.GetPageAsync($"/Admin/Logs?q={token}&from=2026-06-30&to=2026-06-01");
        var garbage = await client.GetPageAsync($"/Admin/Logs?q={token}&from=yesterday&site=nope&level=loud&p=-3");

        Assert.Equal(3, CountOf(all, "data-testid=\"log-row\""));
        Assert.Equal(["global-error"], Rows(errors, token));
        Assert.Equal(["site-warning"], Rows(site, token));
        Assert.Equal(["global-error", "old-info"], Rows(noSite, token).Order(StringComparer.Ordinal));
        Assert.Equal(["site-warning"], Rows(module, token));
        Assert.Equal(["site-warning"], Rows(user, token));
        Assert.Equal(["global-error", "site-warning"], Rows(dates, token).Order(StringComparer.Ordinal));
        Assert.Contains("data-testid=\"filter-error\"", badDates, StringComparison.Ordinal);
        Assert.Equal(3, CountOf(garbage, "data-testid=\"log-row\"")); // unusable values are ignored
        Assert.Contains("data-testid=\"clear-filters\"", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_PagesKeepTheFilters()
    {
        var token = "LOGPAGE" + TestData.UniqueSuffix();
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            for (var i = 0; i < 55; i++)
            {
                db.SystemLogs.Add(Log(token + " n" + i, null, "Error", Day.AddSeconds(i)));
            }

            await db.SaveChangesAsync();
        }

        using var client = new PageClient(factory, GlobalAdmin);
        var first = await client.GetPageAsync($"/Admin/Logs?q={token}&level=Error");
        var second = await client.GetPageAsync($"/Admin/Logs?q={token}&level=Error&p=2");

        Assert.Equal(50, CountOf(first, "data-testid=\"log-row\""));
        Assert.Contains($"href=\"/Admin/Logs?level=Error&amp;q={token}&amp;p=2\"", first, StringComparison.Ordinal);
        Assert.Equal(5, CountOf(second, "data-testid=\"log-row\""));
    }

    [Fact]
    public async Task Details_ShowsExceptionStackTraceProperties_AndLinksTheRequest()
    {
        var token = "LOGPAGE" + TestData.UniqueSuffix();
        var correlationId = "0HN" + TestData.UniqueSuffix() + ":00000003";
        var request = await AddLogAsync(token + " request-summary", null, level: "Warning", correlationId: correlationId);
        var error = await AddLogAsync(token + " <script>alert(1)</script>", null, level: "Error", correlationId: correlationId,
            exception: "System.InvalidOperationException: Boom", stackTrace: "   at OfficeBooking.Some.Method()", properties: """{"DeskCode":"D01"}""");
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync($"/Admin/Logs/Details/{error.Id}?back=%3Fq%3D{token}");
        var notFound = await client.GetAsync("/Admin/Logs/Details/9223372036854775807");

        Assert.Contains("System.InvalidOperationException: Boom", html, StringComparison.Ordinal);
        Assert.Contains("   at OfficeBooking.Some.Method()", html, StringComparison.Ordinal);
        Assert.Contains("&quot;DeskCode&quot;: &quot;D01&quot;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)</script>", html, StringComparison.Ordinal); // encoded
        Assert.Contains($"href=\"/Admin/Logs?cid={Uri.EscapeDataString(correlationId)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/Admin/Logs/Details/{request.Id}", html, StringComparison.Ordinal);
        Assert.Equal(2, CountOf(html, "data-testid=\"related-row\""));
        Assert.Contains($"href=\"/Admin/Logs?q={token}\"", html, StringComparison.Ordinal); // back keeps the filter
        Assert.Equal(HttpStatusCode.NotFound, notFound.Status);
    }

    [Fact]
    public async Task Details_BackLinkIgnoresAnythingButAQueryString()
    {
        var log = await AddLogAsync("LOGPAGE" + TestData.UniqueSuffix(), null);
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync($"/Admin/Logs/Details/{log.Id}?back=https%3A%2F%2Fevil.example");

        Assert.DoesNotContain("evil.example", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/Admin/Logs\" data-testid=\"back-to-list\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminStartPage_LinksTheLogsPortal()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync("/Admin");

        Assert.Contains("href=\"/Admin/Logs\"", html, StringComparison.Ordinal);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private static SystemLog Log(string message, Guid? siteId, string level, DateTimeOffset timestamp, string? module = null,
        string? username = null, string? correlationId = null, string? exception = null, string? stackTrace = null, string? properties = null) => new()
        {
            Timestamp = timestamp,
            Level = level,
            Message = message,
            Module = module,
            Username = username,
            SiteId = siteId,
            CorrelationId = correlationId,
            Exception = exception,
            StackTrace = stackTrace,
            Properties = properties,
        };

    private async Task<SystemLog> AddLogAsync(string message, Guid? siteId, string level = "Warning", string? module = null,
        string? username = null, DateTimeOffset? timestamp = null, string? correlationId = null, string? exception = null,
        string? stackTrace = null, string? properties = null)
    {
        var log = Log(message, siteId, level, timestamp ?? Day, module, username, correlationId, exception, stackTrace, properties);
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.SystemLogs.Add(log);
        await db.SaveChangesAsync();
        return log;
    }

    private async Task<(Guid SiteId, string Username)> NewSiteWithAsync(AppRole role)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, _) = TestData.AddSiteWithDesks(db, deskCount: 0);
        var user = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteRole(user.Id, role, site.Id));
        await db.SaveChangesAsync();
        return (site.Id, user.DomainUsername);
    }

    /// <summary>Message suffixes (after the token) of the listed rows, in page order.</summary>
    private static List<string> Rows(string html, string token)
    {
        var rows = new List<string>();
        var index = 0;
        while ((index = html.IndexOf(token + " ", index, StringComparison.Ordinal)) >= 0)
        {
            index += token.Length + 1;
            var end = html.IndexOf('<', index);
            rows.Add(html[index..end].Trim());
        }

        return rows;
    }

    private static int CountOf(string html, string marker)
    {
        var count = 0;
        var index = 0;
        while ((index = html.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += marker.Length;
        }

        return count;
    }
}
