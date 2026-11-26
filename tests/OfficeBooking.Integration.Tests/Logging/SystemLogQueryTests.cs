using Microsoft.Extensions.Logging.Abstractions;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Logs;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Logging;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Logging;

/// <summary>
/// <see cref="ISystemLogQueries"/> against real PostgreSQL (T18): every filter, paging and ordering, and the access scope
/// (Global Admin everything, Site Admin own sites only, others forbidden). Each test tags its rows with a unique token in
/// the message and always filters on it, because the shared database also receives the app's own log events.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class SystemLogQueryTests(PostgresWebApplicationFactory factory)
{
    private static readonly DateTimeOffset Day = new(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);

    // ---- filters ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Search_ReturnsNewestFirst_WithSiteNames()
    {
        var world = await ArrangeAsync();
        var token = world.Token;
        await AddLogsAsync(
            Log(token, "older", Day.AddHours(-1), siteId: world.SiteA),
            Log(token, "newest", Day.AddHours(1)),
            Log(token, "middle", Day, siteId: world.SiteB));

        var result = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: token));

        Assert.Equal(["newest", "middle", "older"], result.Items.Select(i => Suffix(i.Message, token)));
        Assert.Equal([null, world.SiteBName, world.SiteAName], result.Items.Select(i => i.SiteName));
        Assert.Equal(3, result.TotalCount);
    }

    [Fact]
    public async Task Search_FiltersByUser_CaseInsensitivePart()
    {
        var world = await ArrangeAsync();
        await AddLogsAsync(
            Log(world.Token, "jane", Day, username: "DOMAIN\\jane.doe"),
            Log(world.Token, "john", Day, username: "DOMAIN\\john.roe"),
            Log(world.Token, "anonymous", Day));

        var result = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token, User: "JANE"));

        Assert.Equal(["jane"], result.Items.Select(i => Suffix(i.Message, world.Token)));
    }

    [Fact]
    public async Task Search_FiltersByUtcDateRange_Inclusive()
    {
        var world = await ArrangeAsync();
        await AddLogsAsync(
            Log(world.Token, "before", new DateTimeOffset(2026, 6, 8, 23, 59, 59, TimeSpan.Zero)),
            Log(world.Token, "first-day", new DateTimeOffset(2026, 6, 9, 0, 0, 0, TimeSpan.Zero)),
            Log(world.Token, "last-day", new DateTimeOffset(2026, 6, 10, 23, 59, 59, TimeSpan.Zero)),
            Log(world.Token, "after", new DateTimeOffset(2026, 6, 11, 0, 0, 0, TimeSpan.Zero)));

        var range = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token, From: new DateOnly(2026, 6, 9), To: new DateOnly(2026, 6, 10)));
        var fromOnly = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token, From: new DateOnly(2026, 6, 11)));
        var toOnly = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token, To: new DateOnly(2026, 6, 8)));

        Assert.Equal(["last-day", "first-day"], range.Items.Select(i => Suffix(i.Message, world.Token)));
        Assert.Equal(["after"], fromOnly.Items.Select(i => Suffix(i.Message, world.Token)));
        Assert.Equal(["before"], toOnly.Items.Select(i => Suffix(i.Message, world.Token)));
    }

    [Fact]
    public async Task Search_RejectsEndDateBeforeStartDate()
    {
        var result = await CreateQueries(GlobalAdmin, out var scope).SearchAsync(
            new SystemLogSearch(From: new DateOnly(2026, 6, 10), To: new DateOnly(2026, 6, 9)));
        await scope.DisposeAsync();

        Assert.Equal(AdminOutcome.Invalid, result.Outcome);
        Assert.Contains(nameof(SystemLogSearch.To), result.Errors.Keys);
    }

    [Theory]
    [InlineData("Warning", new[] { "warning", "error", "critical" })]
    [InlineData("error", new[] { "error", "critical" })]
    [InlineData("Critical", new[] { "critical" })]
    [InlineData("Trace", new[] { "debug", "information", "warning", "error", "critical" })]
    [InlineData("nonsense", new[] { "debug", "information", "warning", "error", "critical" })]
    [InlineData(null, new[] { "debug", "information", "warning", "error", "critical" })]
    public async Task Search_FiltersByMinimumLevel(string? minimumLevel, string[] expected)
    {
        var world = await ArrangeAsync();
        var levels = new[] { "Debug", "Information", "Warning", "Error", "Critical" };
        await AddLogsAsync([.. levels.Select((level, i) => Log(world.Token, level.ToLowerInvariant(), Day.AddMinutes(i), level: level))]);

        var result = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token, MinimumLevel: minimumLevel));

        Assert.Equal(Enumerable.Reverse(expected), result.Items.Select(i => Suffix(i.Message, world.Token)));
    }

    [Fact]
    public async Task Search_FiltersBySite_OrEntriesWithoutSite()
    {
        var world = await ArrangeAsync();
        await AddLogsAsync(
            Log(world.Token, "a", Day, siteId: world.SiteA),
            Log(world.Token, "b", Day, siteId: world.SiteB),
            Log(world.Token, "global", Day));

        var siteA = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token, SiteId: world.SiteA));
        var global = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token, WithoutSite: true));

        Assert.Equal(["a"], siteA.Items.Select(i => Suffix(i.Message, world.Token)));
        Assert.Equal(["global"], global.Items.Select(i => Suffix(i.Message, world.Token)));
    }

    [Fact]
    public async Task Search_FiltersByModule_ExactCaseInsensitive()
    {
        var world = await ArrangeAsync();
        await AddLogsAsync(
            Log(world.Token, "booking", Day, module: "Booking"),
            Log(world.Token, "bookings", Day, module: "Bookings"),
            Log(world.Token, "none", Day));

        var result = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token, Module: " booking "));

        Assert.Equal(["booking"], result.Items.Select(i => Suffix(i.Message, world.Token)));
    }

    [Fact]
    public async Task Search_FreeText_MatchesMessageExceptionAndRequestPath_CaseInsensitive_WildcardsLiteral()
    {
        var world = await ArrangeAsync();
        var needle = "Zq" + TestData.UniqueSuffix();
        await AddLogsAsync(
            Log(world.Token, "in-message " + needle.ToLowerInvariant(), Day),
            Log(world.Token, "in-exception", Day, exception: "System.InvalidOperationException: " + needle.ToUpperInvariant()),
            Log(world.Token, "in-path", Day, requestPath: "/Admin/" + needle),
            Log(world.Token, "nowhere", Day),
            Log(world.Token, "percent 100%_done", Day));

        var byNeedle = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: needle));
        var wildcard = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token + " percent 100%_"));
        var wildcardMiss = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token + " percent 1_0"));

        Assert.Equal(3, byNeedle.TotalCount);
        Assert.Single(wildcard.Items);
        Assert.Empty(wildcardMiss.Items); // "_" is not a wildcard
    }

    [Fact]
    public async Task Search_FiltersByCorrelationId_AndCombinesFilters()
    {
        var world = await ArrangeAsync();
        var correlationId = "0HN" + TestData.UniqueSuffix() + ":00000001";
        await AddLogsAsync(
            Log(world.Token, "request-info", Day, correlationId: correlationId, level: "Information"),
            Log(world.Token, "request-error", Day.AddSeconds(1), correlationId: correlationId, level: "Error"),
            Log(world.Token, "other-request", Day, correlationId: correlationId + "x", level: "Error"));

        var request = await SearchAsync(GlobalAdmin, new SystemLogSearch(CorrelationId: correlationId));
        var requestErrors = await SearchAsync(GlobalAdmin, new SystemLogSearch(CorrelationId: correlationId, MinimumLevel: "Error"));

        Assert.Equal(["request-error", "request-info"], request.Items.Select(i => Suffix(i.Message, world.Token)));
        Assert.Equal(["request-error"], requestErrors.Items.Select(i => Suffix(i.Message, world.Token)));
    }

    [Fact]
    public async Task Search_IsPagedServerSide_AndClampsThePage()
    {
        var world = await ArrangeAsync();
        await AddLogsAsync([.. Enumerable.Range(0, SystemLogQueries.PageSize + 5).Select(i => Log(world.Token, "n" + i, Day.AddSeconds(i)))]);

        var first = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token));
        var second = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token, Page: 2));
        var beyond = await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token, Page: 99));

        Assert.Equal(SystemLogQueries.PageSize, first.Items.Count);
        Assert.Equal(2, first.TotalPages);
        Assert.Equal("n" + (SystemLogQueries.PageSize + 4), Suffix(first.Items[0].Message, world.Token));
        Assert.Equal(["n4", "n3", "n2", "n1", "n0"], second.Items.Select(i => Suffix(i.Message, world.Token)));
        Assert.Equal(2, beyond.Page);
    }

    [Fact]
    public async Task Search_ShortensLongMessagesInTheList_ButNotInTheDetails()
    {
        var world = await ArrangeAsync();
        var log = Log(world.Token, new string('x', 1000), Day);
        await AddLogsAsync(log);

        var item = Assert.Single((await SearchAsync(GlobalAdmin, new SystemLogSearch(Text: world.Token))).Items);
        var details = await GetAsync(GlobalAdmin, log.Id);

        Assert.Equal(SystemLogQueries.ListMessageLength, item.Message.Length);
        Assert.Equal(log.Message, details.Value!.Message);
    }

    // ---- access scope ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SiteAdmin_SeesOnlyEntriesOfAdministeredSites()
    {
        var world = await ArrangeAsync();
        await AddLogsAsync(
            Log(world.Token, "a", Day, siteId: world.SiteA),
            Log(world.Token, "b", Day, siteId: world.SiteB),
            Log(world.Token, "global", Day));
        var siteAdminA = new Scope(false, world.SiteA);

        var all = await SearchAsync(siteAdminA, new SystemLogSearch(Text: world.Token));
        var otherSite = await SearchAsync(siteAdminA, new SystemLogSearch(Text: world.Token, SiteId: world.SiteB));
        var withoutSite = await SearchAsync(siteAdminA, new SystemLogSearch(Text: world.Token, WithoutSite: true));
        var sites = await ListSitesAsync(siteAdminA);

        Assert.Equal(["a"], all.Items.Select(i => Suffix(i.Message, world.Token)));
        Assert.Empty(otherSite.Items);
        Assert.Empty(withoutSite.Items);
        Assert.Equal([world.SiteA], sites);
    }

    [Fact]
    public async Task GlobalAdmin_SeesAllSites_InTheSiteFilter()
    {
        var world = await ArrangeAsync();

        var sites = await ListSitesAsync(GlobalAdmin);

        Assert.Contains(world.SiteA, sites);
        Assert.Contains(world.SiteB, sites);
    }

    [Fact]
    public async Task RegularUserAndSiteManager_AreForbidden()
    {
        var world = await ArrangeAsync();
        var log = Log(world.Token, "a", Day, siteId: world.SiteA);
        await AddLogsAsync(log);
        var user = new Scope(false);
        var siteManager = new Scope(false, administered: [], managed: [world.SiteA]);

        foreach (var viewer in new[] { user, siteManager })
        {
            await using var _ = CreateScope(viewer, out var queries);
            Assert.Equal(AdminOutcome.Forbidden, (await queries.SearchAsync(new SystemLogSearch(Text: world.Token))).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await queries.GetAsync(log.Id)).Outcome);
            Assert.Empty(await queries.ListFilterSitesAsync());
        }
    }

    [Fact]
    public async Task Get_SiteAdmin_AllowedForOwnSite_ForbiddenForOtherSiteAndGlobalEntries()
    {
        var world = await ArrangeAsync();
        var own = Log(world.Token, "own", Day, siteId: world.SiteA);
        var other = Log(world.Token, "other", Day, siteId: world.SiteB);
        var global = Log(world.Token, "global", Day);
        await AddLogsAsync(own, other, global);
        var siteAdminA = new Scope(false, world.SiteA);

        Assert.Equal(AdminOutcome.Success, (await GetAsync(siteAdminA, own.Id)).Outcome);
        Assert.Equal(AdminOutcome.Forbidden, (await GetAsync(siteAdminA, other.Id)).Outcome);
        Assert.Equal(AdminOutcome.Forbidden, (await GetAsync(siteAdminA, global.Id)).Outcome);
        Assert.Equal(AdminOutcome.Success, (await GetAsync(GlobalAdmin, global.Id)).Outcome);
        Assert.Equal(AdminOutcome.NotFound, (await GetAsync(GlobalAdmin, long.MaxValue)).Outcome);
    }

    [Fact]
    public async Task Get_ReturnsAllFields_IndentedProperties_AndRelatedEntriesInScope()
    {
        var world = await ArrangeAsync();
        var correlationId = "0HN" + TestData.UniqueSuffix() + ":00000002";
        var request = Log(world.Token, "request", Day, correlationId: correlationId, siteId: world.SiteA, requestPath: "/Admin/Sites");
        var error = Log(world.Token, "error", Day.AddMilliseconds(5), correlationId: correlationId, siteId: world.SiteA, level: "Error",
            exception: "System.InvalidOperationException: Boom", stackTrace: "   at Some.Method()", properties: """{"DeskCode":"D01","Count":2}""",
            module: "Admin", action: "UpdateSite", username: "DOMAIN\\jane.doe");
        var globalPart = Log(world.Token, "global-part", Day.AddMilliseconds(10), correlationId: correlationId);
        await AddLogsAsync(request, error, globalPart);

        var asGlobal = (await GetAsync(GlobalAdmin, error.Id)).Value!;
        var asSiteAdmin = (await GetAsync(new Scope(false, world.SiteA), error.Id)).Value!;

        Assert.Equal("System.InvalidOperationException: Boom", asGlobal.Exception);
        Assert.Equal("   at Some.Method()", asGlobal.StackTrace);
        Assert.Equal(("Admin", "UpdateSite", "DOMAIN\\jane.doe", world.SiteAName), (asGlobal.Module, asGlobal.Action, asGlobal.Username, asGlobal.SiteName));
        Assert.Contains("\n", asGlobal.Properties, StringComparison.Ordinal);
        Assert.Contains("\"DeskCode\": \"D01\"", asGlobal.Properties, StringComparison.Ordinal);
        Assert.Equal([request.Id, error.Id, globalPart.Id], asGlobal.Related.Select(r => r.Id));
        Assert.Equal(3, asGlobal.RelatedTotal);
        Assert.Equal([request.Id, error.Id], asSiteAdmin.Related.Select(r => r.Id)); // the global entry stays hidden
        Assert.Equal(2, asSiteAdmin.RelatedTotal);
    }

    [Fact]
    public async Task Get_EmptyPropertiesAreOmitted()
    {
        var world = await ArrangeAsync();
        var empty = Log(world.Token, "empty", Day, properties: "{}");
        var none = Log(world.Token, "none", Day);
        await AddLogsAsync(empty, none);

        Assert.Null((await GetAsync(GlobalAdmin, empty.Id)).Value!.Properties);
        Assert.Null((await GetAsync(GlobalAdmin, none.Id)).Value!.Properties);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private static readonly Scope GlobalAdmin = new(true);

    private sealed record World(string Token, Guid SiteA, string SiteAName, Guid SiteB, string SiteBName);

    private async Task<World> ArrangeAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (a, _, _) = TestData.AddSiteWithDesks(db, 0);
        var (b, _, _) = TestData.AddSiteWithDesks(db, 0);
        await db.SaveChangesAsync();
        return new World("LOGTEST" + TestData.UniqueSuffix(), a.Id, a.Name, b.Id, b.Name);
    }

    private static SystemLog Log(
        string token,
        string text,
        DateTimeOffset timestamp,
        string level = "Warning",
        Guid? siteId = null,
        string? username = null,
        string? module = null,
        string? action = null,
        string? exception = null,
        string? stackTrace = null,
        string? correlationId = null,
        string? requestPath = null,
        string? properties = null) => new()
        {
            Timestamp = timestamp,
            Level = level,
            Message = token + " " + text,
            MessageTemplate = token + " {Text}",
            Module = module,
            Action = action,
            Username = username,
            SiteId = siteId,
            Exception = exception,
            StackTrace = stackTrace,
            CorrelationId = correlationId,
            RequestPath = requestPath,
            Properties = properties,
        };

    private static string Suffix(string message, string token) => message[(token.Length + 1)..];

    private async Task AddLogsAsync(params SystemLog[] logs)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.SystemLogs.AddRange(logs);
        await db.SaveChangesAsync();
    }

    private SystemLogQueries CreateQueries(IAccessScope viewer, out Microsoft.Extensions.DependencyInjection.AsyncServiceScope scope)
    {
        var (serviceScope, db) = factory.CreateDbContext();
        scope = serviceScope;
        return new SystemLogQueries(db, viewer, NullLogger<SystemLogQueries>.Instance);
    }

    private Microsoft.Extensions.DependencyInjection.AsyncServiceScope CreateScope(IAccessScope viewer, out SystemLogQueries queries)
    {
        queries = CreateQueries(viewer, out var scope);
        return scope;
    }

    private async Task<Application.Admin.Users.PagedResult<SystemLogListItem>> SearchAsync(IAccessScope viewer, SystemLogSearch search)
    {
        await using var _ = CreateScope(viewer, out var queries);
        var result = await queries.SearchAsync(search);
        Assert.Equal(AdminOutcome.Success, result.Outcome);
        return result.Value!;
    }

    private async Task<AdminResult<SystemLogDetails>> GetAsync(IAccessScope viewer, long id)
    {
        await using var _ = CreateScope(viewer, out var queries);
        return await queries.GetAsync(id);
    }

    private async Task<List<Guid>> ListSitesAsync(IAccessScope viewer)
    {
        await using var _ = CreateScope(viewer, out var queries);
        return [.. (await queries.ListFilterSitesAsync()).Select(s => s.Id)];
    }

    private sealed class Scope(bool isGlobalAdmin, Guid[]? administered = null, Guid[]? managed = null) : IAccessScope
    {
        public Scope(bool isGlobalAdmin, Guid administeredSite)
            : this(isGlobalAdmin, [administeredSite])
        {
        }

        public bool IsGlobalAdmin { get; } = isGlobalAdmin;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = (administered ?? []).ToHashSet();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = (managed ?? []).ToHashSet();
    }
}
