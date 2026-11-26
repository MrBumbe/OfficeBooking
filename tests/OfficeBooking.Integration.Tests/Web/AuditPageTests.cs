using System.Globalization;
using System.Net;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Audit log viewer pages (T19): who may open them (allowed + forbidden), Site Admin scope, query-string filters, the
/// diff view with its links (entity history, same request, system logs), and the "History" links on the desk, location
/// and occupancy pages (site admins only).
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class AuditPageTests(PostgresWebApplicationFactory factory)
{
    private const string User = "DOMAIN\\test.user1";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    private static readonly DateTimeOffset Day = new(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AuditPages_AreForbiddenForRegularUserAndSiteManager()
    {
        var world = await NewSiteWithAsync(AppRole.SiteManager);
        var entry = await AddEntryAsync(Entry("AUDPAGE" + TestData.UniqueSuffix(), nameof(Desk), world.DeskId.ToString(), world.SiteId));
        using var user = new PageClient(factory, User);
        using var siteManager = new PageClient(factory, world.Username);

        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/Admin/Audit")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync($"/Admin/Audit/Details/{entry.Id}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await siteManager.GetAsync("/Admin/Audit")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await siteManager.GetAsync($"/Admin/Audit/Details/{entry.Id}")).Status);
    }

    [Fact]
    public async Task SiteAdmin_SeesOwnSiteEntriesOnly_AndCannotOpenOthers()
    {
        var token = "AUDPAGE" + TestData.UniqueSuffix();
        var world = await NewSiteWithAsync(AppRole.SiteAdmin);
        var other = await NewSiteWithAsync(AppRole.SiteAdmin);
        var own = await AddEntryAsync(Entry(token, nameof(Desk), "own-entry", world.SiteId));
        var foreign = await AddEntryAsync(Entry(token, nameof(Desk), "other-entry", other.SiteId));
        var global = await AddEntryAsync(Entry(token, "AppSetting", "global-entry", null));
        using var client = new PageClient(factory, world.Username);

        var list = await client.GetPageAsync($"/Admin/Audit?user={token}");

        Assert.Contains("own-entry", list, StringComparison.Ordinal);
        Assert.DoesNotContain("other-entry", list, StringComparison.Ordinal);
        Assert.DoesNotContain("global-entry", list, StringComparison.Ordinal);
        Assert.DoesNotContain("No site (global)", list, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Admin/Audit/Details/{own.Id}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Audit/Details/{foreign.Id}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Audit/Details/{global.Id}")).Status);
    }

    [Fact]
    public async Task GlobalAdmin_FiltersThroughTheQueryString()
    {
        var token = "AUDPAGE" + TestData.UniqueSuffix();
        var world = await NewSiteWithAsync(AppRole.SiteAdmin);
        await AddEntryAsync(Entry(token, nameof(Desk), world.DeskId.ToString(), world.SiteId, AuditActions.Modified));
        await AddEntryAsync(Entry(token, nameof(Booking), "booking-x", world.SiteId, AuditActions.BookingCancelled));
        await AddEntryAsync(Entry(token, "AppSetting", "setting-x", null, timestamp: Day.AddDays(-30)));
        using var client = new PageClient(factory, GlobalAdmin);

        var all = await client.GetPageAsync($"/Admin/Audit?user={token}");
        var type = await client.GetPageAsync($"/Admin/Audit?user={token}&type=booking");
        var action = await client.GetPageAsync($"/Admin/Audit?user={token}&act=Modified");
        var site = await client.GetPageAsync($"/Admin/Audit?user={token}&site={world.SiteId}");
        var noSite = await client.GetPageAsync($"/Admin/Audit?user={token}&site=none");
        var history = await client.GetPageAsync($"/Admin/Audit?type=Desk&id={world.DeskId}&user={token}");
        var badDates = await client.GetPageAsync($"/Admin/Audit?user={token}&from=2026-06-30&to=2026-06-01");
        var garbage = await client.GetPageAsync($"/Admin/Audit?user={token}&from=yesterday&site=nope&type=x&act=y&p=-3");

        Assert.Equal(3, CountOf(all, "data-testid=\"audit-row\""));
        Assert.Equal(1, CountOf(type, "data-testid=\"audit-row\""));
        Assert.Contains("Booking cancelled", type, StringComparison.Ordinal);
        Assert.Equal(1, CountOf(action, "data-testid=\"audit-row\""));
        Assert.Equal(2, CountOf(site, "data-testid=\"audit-row\""));
        Assert.Equal(1, CountOf(noSite, "data-testid=\"audit-row\""));
        Assert.Contains("History of Desk D01", history, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"entity-filter\"", history, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"filter-error\"", badDates, StringComparison.Ordinal);
        Assert.Equal(3, CountOf(garbage, "data-testid=\"audit-row\""));
    }

    [Fact]
    public async Task List_PagesKeepTheFilters()
    {
        var token = "AUDPAGE" + TestData.UniqueSuffix();
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            for (var i = 0; i < 55; i++)
            {
                db.AuditEntries.Add(Entry(token, nameof(Desk), "n" + i, null, timestamp: Day.AddSeconds(i)));
            }

            await db.SaveChangesAsync();
        }

        using var client = new PageClient(factory, GlobalAdmin);
        var first = await client.GetPageAsync($"/Admin/Audit?user={token}&type=Desk");
        var second = await client.GetPageAsync($"/Admin/Audit?user={token}&type=Desk&p=2");

        Assert.Equal(50, CountOf(first, "data-testid=\"audit-row\""));
        Assert.Contains($"href=\"/Admin/Audit?type=Desk&amp;user={token}&amp;p=2\"", first, StringComparison.Ordinal);
        Assert.Equal(5, CountOf(second, "data-testid=\"audit-row\""));
    }

    [Fact]
    public async Task Details_ShowOldAndNewValues_Encoded_WithEntityRequestAndLogLinks()
    {
        var token = "AUDPAGE" + TestData.UniqueSuffix();
        var world = await NewSiteWithAsync(AppRole.SiteAdmin);
        var correlationId = "0HN" + TestData.UniqueSuffix() + ":00000004";
        var sibling = await AddEntryAsync(Entry(token, nameof(Desk), Guid.NewGuid().ToString(), world.SiteId, correlationId: correlationId));
        var entry = await AddEntryAsync(Entry(token, nameof(Desk), world.DeskId.ToString(), world.SiteId, AuditActions.Modified,
            oldValues: """{"Name": "<script>alert(1)</script>", "Capacity": 1}""",
            newValues: """{"Name": "Window", "Capacity": 2}""",
            correlationId: correlationId));
        using var client = new PageClient(factory, world.Username);

        var html = await client.GetPageAsync($"/Admin/Audit/Details/{entry.Id}?back=%3Fuser%3D{token}");
        var notFound = await client.GetAsync("/Admin/Audit/Details/9223372036854775807");
        var evilBack = await client.GetPageAsync($"/Admin/Audit/Details/{entry.Id}?back=https%3A%2F%2Fevil.example");

        Assert.Equal(2, CountOf(html, "data-testid=\"audit-diff-row\""));
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)</script>", html, StringComparison.Ordinal);
        Assert.Contains("Window", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"audit-entity\">D01<", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/Admin/Audit?type=Desk&amp;id={world.DeskId}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/Admin/Logs?cid={Uri.EscapeDataString(correlationId)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/Admin/Audit/Details/{sibling.Id}", html, StringComparison.Ordinal);
        Assert.Equal(2, CountOf(html, "data-testid=\"related-row\""));
        Assert.Contains($"href=\"/Admin/Audit?user={token}\"", html, StringComparison.Ordinal); // back keeps the filter
        Assert.Equal(HttpStatusCode.NotFound, notFound.Status);
        Assert.DoesNotContain("evil.example", evilBack, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HistoryLinks_ShowForSiteAdmins_NotForSiteManagers()
    {
        var admin = await NewSiteWithAsync(AppRole.SiteAdmin);
        var manager = await NewSiteWithAsync(AppRole.SiteManager);
        using var adminClient = new PageClient(factory, admin.Username);
        using var managerClient = new PageClient(factory, manager.Username);

        var deskAsAdmin = await adminClient.GetPageAsync($"/Admin/Sites/Desks/Edit/{admin.DeskId}");
        var floorAsAdmin = await adminClient.GetPageAsync($"/Admin/Sites/Floors/Details/{admin.FloorId}");
        var siteAsAdmin = await adminClient.GetPageAsync($"/Admin/Sites/Details/{admin.SiteId}");
        var deskAsManager = await managerClient.GetPageAsync($"/Admin/Sites/Desks/Edit/{manager.DeskId}");
        var floorAsManager = await managerClient.GetPageAsync($"/Admin/Sites/Floors/Details/{manager.FloorId}");

        Assert.Contains($"href=\"/Admin/Audit?type=Desk&amp;id={admin.DeskId}\"", deskAsAdmin, StringComparison.Ordinal);
        Assert.Contains($"href=\"/Admin/Audit?type=Floor&amp;id={admin.FloorId}\"", floorAsAdmin, StringComparison.Ordinal);
        Assert.Contains($"href=\"/Admin/Audit?type=Site&amp;id={admin.SiteId}\"", siteAsAdmin, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"history-link\"", deskAsManager, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"history-link\"", floorAsManager, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Occupancy_LinksBookingHistory_ForSiteAdminsOnly()
    {
        var admin = await NewSiteWithAsync(AppRole.SiteAdmin);
        var stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, stockholm).DateTime).AddDays(2);
        var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(8, 0)), stockholm), TimeSpan.Zero);
        Guid bookingId;
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var booker = TestData.AddUser(db);
            var booking = Booking.Create(admin.DeskId, booker.Id, start, start.AddHours(9), DateTimeOffset.UtcNow);
            db.Bookings.Add(booking);
            await db.SaveChangesAsync();
            bookingId = booking.Id;
        }

        var url = $"/Occupancy?site={admin.SiteId}&floor={admin.FloorId}&date={day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        using var adminClient = new PageClient(factory, admin.Username);
        using var userClient = new PageClient(factory, User);

        var asAdmin = await adminClient.GetPageAsync(url);
        var asUser = await userClient.GetPageAsync(url);

        Assert.Contains($"href=\"/Admin/Audit?type=Booking&amp;id={bookingId}\"", asAdmin, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"history-link\"", asUser, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminStartPage_LinksTheAuditLog()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync("/Admin");

        Assert.Contains("href=\"/Admin/Audit\"", html, StringComparison.Ordinal);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private sealed record World(Guid SiteId, Guid FloorId, Guid DeskId, string Username);

    private static AuditEntry Entry(
        string token,
        string entityType,
        string entityId,
        Guid? siteId,
        string action = AuditActions.Created,
        DateTimeOffset? timestamp = null,
        string? oldValues = null,
        string? newValues = null,
        string? correlationId = null) => new()
        {
            Timestamp = timestamp ?? Day,
            Username = "DOMAIN\\" + token.ToLowerInvariant(),
            EntityType = entityType,
            EntityId = entityId,
            Action = action,
            OldValues = oldValues,
            NewValues = newValues,
            SiteId = siteId,
            CorrelationId = correlationId,
        };

    private async Task<AuditEntry> AddEntryAsync(AuditEntry entry)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.AuditEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry;
    }

    /// <summary>A new site with one desk (D01) and a user holding <paramref name="role"/> on it.</summary>
    private async Task<World> NewSiteWithAsync(AppRole role)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, area, desks) = TestData.AddSiteWithDesks(db, deskCount: 1);
        var user = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteRole(user.Id, role, site.Id));
        await db.SaveChangesAsync();
        return new World(site.Id, area.FloorId, desks[0].Id, user.DomainUsername);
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
