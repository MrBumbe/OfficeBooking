using Microsoft.Extensions.Logging.Abstractions;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Audit;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Auditing;

/// <summary>
/// <see cref="IAuditQueries"/> against real PostgreSQL (T19): every filter, paging, entity labels, the diff of a real
/// interceptor-written entry, and the access scope (Global Admin everything, Site Admin own sites only, others forbidden).
/// Each test writes its rows with a unique acting user and always filters on it, because the shared database also
/// receives audit rows from other tests.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class AuditQueryTests(PostgresWebApplicationFactory factory)
{
    private static readonly DateTimeOffset Day = new(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);

    // ---- list and filters ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Search_ReturnsNewestFirst_WithSiteNamesLabelsAndChangedProperties()
    {
        var world = await ArrangeAsync();
        await AddAsync(
            Entry(world, nameof(Desk), world.DeskId.ToString(), AuditActions.Modified, Day.AddHours(-1), world.SiteA,
                oldValues: """{"Code": "OLD", "Name": null}""", newValues: """{"Code": "D01", "Name": "Window"}"""),
            Entry(world, "AppSetting", "Logging:RetentionDays", AuditActions.Modified, Day.AddHours(1), null,
                oldValues: """{"Value": "90"}""", newValues: """{"Value": "30"}"""),
            Entry(world, nameof(Site), world.SiteB.ToString(), AuditActions.Created, Day, world.SiteB, newValues: """{"Name": "x"}"""));

        var result = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token));

        Assert.Equal(["AppSetting", nameof(Site), nameof(Desk)], result.Items.Select(i => i.EntityType));
        Assert.Equal([null, world.SiteBName, world.SiteAName], result.Items.Select(i => i.SiteName));
        Assert.Equal([null, world.SiteBName, "D01"], result.Items.Select(i => i.EntityLabel)); // current names from the DB
        Assert.Equal(["Code", "Name"], result.Items[2].ChangedProperties);
        Assert.Equal(3, result.TotalCount);
    }

    [Fact]
    public async Task Search_FiltersByEntityTypeAndId_IdCaseInsensitive()
    {
        var world = await ArrangeAsync();
        var otherDesk = Guid.NewGuid();
        await AddAsync(
            Entry(world, nameof(Desk), world.DeskId.ToString(), AuditActions.Created, Day, world.SiteA),
            Entry(world, nameof(Desk), world.DeskId.ToString(), AuditActions.Modified, Day.AddMinutes(1), world.SiteA),
            Entry(world, nameof(Desk), otherDesk.ToString(), AuditActions.Created, Day, world.SiteA),
            Entry(world, nameof(Booking), world.DeskId.ToString(), AuditActions.Created, Day, world.SiteA));

        var desk = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, EntityType: "desk", EntityId: world.DeskId.ToString().ToUpperInvariant()));
        var desks = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, EntityType: nameof(Desk)));
        var unknownType = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, EntityType: "Spaceship"));

        Assert.Equal([AuditActions.Modified, AuditActions.Created], desk.Items.Select(i => i.Action));
        Assert.Equal(3, desks.TotalCount);
        Assert.Equal(4, unknownType.TotalCount); // unknown type = no filter
    }

    [Fact]
    public async Task Search_FiltersByUser_CaseInsensitivePart()
    {
        var world = await ArrangeAsync();
        await AddAsync(
            Entry(world, nameof(Desk), "1", AuditActions.Created, Day, world.SiteA, username: $"DOMAIN\\jane.{world.Token}"),
            Entry(world, nameof(Desk), "2", AuditActions.Created, Day, world.SiteA, username: $"DOMAIN\\john.{world.Token}"));

        var result = await SearchAsync(GlobalAdmin, new AuditSearch(User: $"JANE.{world.Token.ToLowerInvariant()}"));

        Assert.Equal(["1"], result.Items.Select(i => i.EntityId));
    }

    [Fact]
    public async Task Search_FiltersByUtcDateRange_Inclusive()
    {
        var world = await ArrangeAsync();
        await AddAsync(
            Entry(world, nameof(Desk), "before", AuditActions.Created, new DateTimeOffset(2026, 6, 8, 23, 59, 59, TimeSpan.Zero), null),
            Entry(world, nameof(Desk), "first", AuditActions.Created, new DateTimeOffset(2026, 6, 9, 0, 0, 0, TimeSpan.Zero), null),
            Entry(world, nameof(Desk), "last", AuditActions.Created, new DateTimeOffset(2026, 6, 10, 23, 59, 59, TimeSpan.Zero), null),
            Entry(world, nameof(Desk), "after", AuditActions.Created, new DateTimeOffset(2026, 6, 11, 0, 0, 0, TimeSpan.Zero), null));

        var range = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, From: new DateOnly(2026, 6, 9), To: new DateOnly(2026, 6, 10)));
        var fromOnly = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, From: new DateOnly(2026, 6, 11)));
        var toOnly = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, To: new DateOnly(2026, 6, 8)));

        Assert.Equal(["last", "first"], range.Items.Select(i => i.EntityId));
        Assert.Equal(["after"], fromOnly.Items.Select(i => i.EntityId));
        Assert.Equal(["before"], toOnly.Items.Select(i => i.EntityId));
    }

    [Fact]
    public async Task Search_RejectsEndDateBeforeStartDate()
    {
        var (queries, scope) = CreateQueries(GlobalAdmin);
        await using var _ = scope;

        var result = await queries.SearchAsync(new AuditSearch(From: new DateOnly(2026, 6, 10), To: new DateOnly(2026, 6, 9)));

        Assert.Equal(AdminOutcome.Invalid, result.Outcome);
        Assert.Contains(nameof(AuditSearch.To), result.Errors.Keys);
    }

    [Fact]
    public async Task Search_FiltersByAction_UnknownActionIgnored()
    {
        var world = await ArrangeAsync();
        await AddAsync(
            Entry(world, nameof(Booking), "cancelled", AuditActions.BookingCancelled, Day, world.SiteA),
            Entry(world, nameof(Booking), "created", AuditActions.Created, Day, world.SiteA));

        var cancelled = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, Action: "bookingcancelled"));
        var unknown = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, Action: "Exploded"));

        Assert.Equal(["cancelled"], cancelled.Items.Select(i => i.EntityId));
        Assert.Equal(2, unknown.TotalCount);
    }

    [Fact]
    public async Task Search_FiltersBySite_OrEntriesWithoutSite_AndByCorrelationId()
    {
        var world = await ArrangeAsync();
        var correlationId = "0HN" + TestData.UniqueSuffix() + ":00000001";
        await AddAsync(
            Entry(world, nameof(Desk), "a", AuditActions.Created, Day, world.SiteA, correlationId: correlationId),
            Entry(world, nameof(Desk), "b", AuditActions.Created, Day, world.SiteB, correlationId: correlationId),
            Entry(world, "AppSetting", "global", AuditActions.Modified, Day, null));

        var siteA = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, SiteId: world.SiteA));
        var global = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, WithoutSite: true));
        var request = await SearchAsync(GlobalAdmin, new AuditSearch(CorrelationId: correlationId));

        Assert.Equal(["a"], siteA.Items.Select(i => i.EntityId));
        Assert.Equal(["global"], global.Items.Select(i => i.EntityId));
        Assert.Equal(["a", "b"], request.Items.Select(i => i.EntityId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Search_PagesFiftyAtATime_AndClampsThePage()
    {
        var world = await ArrangeAsync();
        await AddAsync([.. Enumerable.Range(0, 55).Select(i => Entry(world, nameof(Desk), "n" + i, AuditActions.Created, Day.AddSeconds(i), null))]);

        var first = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token));
        var second = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, Page: 2));
        var beyond = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token, Page: 99));

        Assert.Equal(AuditQueries.PageSize, first.Items.Count);
        Assert.Equal("n54", first.Items[0].EntityId);
        Assert.Equal(5, second.Items.Count);
        Assert.Equal(2, beyond.Page);
        Assert.Equal(55, beyond.TotalCount);
    }

    [Fact]
    public async Task Search_LabelsDeletedEntitiesFromTheirStoredValues()
    {
        var world = await ArrangeAsync();
        await AddAsync(Entry(world, nameof(Desk), Guid.NewGuid().ToString(), AuditActions.Deleted, Day, world.SiteA,
            oldValues: """{"Code": "GONE1", "Name": "Old desk"}"""));

        var item = Assert.Single((await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token))).Items);

        Assert.Equal("GONE1", item.EntityLabel);
    }

    // ---- scope -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SiteAdmin_SeesOnlyOwnSiteEntries_NotOtherSitesOrGlobalOnes()
    {
        var world = await ArrangeAsync();
        await AddAsync(
            Entry(world, nameof(Desk), "own", AuditActions.Created, Day, world.SiteA),
            Entry(world, nameof(Desk), "other", AuditActions.Created, Day, world.SiteB),
            Entry(world, "User", "global", AuditActions.Deactivated, Day, null));
        var siteAdminA = new Scope(false, [world.SiteA]);

        var all = await SearchAsync(siteAdminA, new AuditSearch(User: world.Token));
        var otherSite = await SearchAsync(siteAdminA, new AuditSearch(User: world.Token, SiteId: world.SiteB));
        var withoutSite = await SearchAsync(siteAdminA, new AuditSearch(User: world.Token, WithoutSite: true));
        var global = await SearchAsync(GlobalAdmin, new AuditSearch(User: world.Token));

        Assert.Equal(["own"], all.Items.Select(i => i.EntityId));
        Assert.Empty(otherSite.Items);
        Assert.Empty(withoutSite.Items);
        Assert.Equal(3, global.TotalCount);
    }

    [Fact]
    public async Task UsersAndSiteManagers_AreForbidden()
    {
        var world = await ArrangeAsync();
        var entry = Entry(world, nameof(Desk), "x", AuditActions.Created, Day, world.SiteA);
        await AddAsync(entry);

        foreach (var viewer in new[] { new Scope(false), new Scope(false, managed: [world.SiteA]) })
        {
            var (queries, scope) = CreateQueries(viewer);
            await using var _ = scope;
            Assert.Equal(AdminOutcome.Forbidden, (await queries.SearchAsync(new AuditSearch(User: world.Token))).Outcome);
            Assert.Equal(AdminOutcome.Forbidden, (await queries.GetAsync(entry.Id)).Outcome);
            Assert.Empty(await queries.ListFilterSitesAsync());
        }
    }

    [Fact]
    public async Task Details_AreForbiddenOutsideTheScope_AndNotFoundForUnknownIds()
    {
        var world = await ArrangeAsync();
        var own = Entry(world, nameof(Desk), "own", AuditActions.Created, Day, world.SiteA);
        var other = Entry(world, nameof(Desk), "other", AuditActions.Created, Day, world.SiteB);
        var global = Entry(world, "AppSetting", "global", AuditActions.Modified, Day, null);
        await AddAsync(own, other, global);
        var siteAdminA = new Scope(false, [world.SiteA]);

        Assert.Equal(AdminOutcome.Success, (await GetAsync(siteAdminA, own.Id)).Outcome);
        Assert.Equal(AdminOutcome.Forbidden, (await GetAsync(siteAdminA, other.Id)).Outcome);
        Assert.Equal(AdminOutcome.Forbidden, (await GetAsync(siteAdminA, global.Id)).Outcome);
        Assert.Equal(AdminOutcome.Success, (await GetAsync(GlobalAdmin, global.Id)).Outcome);
        Assert.Equal(AdminOutcome.NotFound, (await GetAsync(GlobalAdmin, long.MaxValue)).Outcome);
    }

    [Fact]
    public async Task Details_RelatedEntriesOfTheRequest_AreFilteredByTheScope()
    {
        var world = await ArrangeAsync();
        var correlationId = "0HN" + TestData.UniqueSuffix() + ":00000002";
        var first = Entry(world, nameof(Desk), "first", AuditActions.Created, Day, world.SiteA, correlationId: correlationId);
        var second = Entry(world, nameof(Desk), "second", AuditActions.Created, Day, world.SiteA, correlationId: correlationId);
        var otherSite = Entry(world, nameof(Desk), "other-site", AuditActions.Created, Day, world.SiteB, correlationId: correlationId);
        await AddAsync(first, second, otherSite);

        var asGlobal = (await GetAsync(GlobalAdmin, second.Id)).Value!;
        var asSiteAdmin = (await GetAsync(new Scope(false, [world.SiteA]), second.Id)).Value!;

        Assert.Equal(3, asGlobal.RelatedTotal);
        Assert.Equal(["first", "second", "other-site"], asGlobal.Related.Select(r => r.EntityId));
        Assert.Equal(2, asSiteAdmin.RelatedTotal);
        Assert.Equal(["first", "second"], asSiteAdmin.Related.Select(r => r.EntityId));
    }

    [Fact]
    public async Task ListFilterSites_IsScoped()
    {
        var world = await ArrangeAsync();

        var (siteAdminQueries, scope) = CreateQueries(new Scope(false, [world.SiteA]));
        await using var _ = scope;
        var sites = (await siteAdminQueries.ListFilterSitesAsync()).Select(s => s.Id).ToList();

        Assert.Equal([world.SiteA], sites);
    }

    // ---- real interceptor output -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Details_ShowOldAndNewValuesOfARealDeskUpdate()
    {
        Guid deskId;
        Guid siteId;
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var (site, _, desks) = TestData.AddSiteWithDesks(db, 1);
            await db.SaveChangesAsync();
            desks[0].Update(desks[0].AreaId, "UPD" + TestData.UniqueSuffix()[..4], "Window seat", desks[0].ResourceType, desks[0].Capacity);
            await db.SaveChangesAsync();
            deskId = desks[0].Id;
            siteId = site.Id;
        }

        var history = await SearchAsync(new Scope(false, [siteId]), new AuditSearch(EntityType: nameof(Desk), EntityId: deskId.ToString()));
        var update = history.Items[0];
        var details = (await GetAsync(new Scope(false, [siteId]), update.Id)).Value!;

        Assert.Equal([AuditActions.Modified, AuditActions.Created], history.Items.Select(i => i.Action));
        Assert.StartsWith("UPD", details.EntityLabel, StringComparison.Ordinal);
        var code = Assert.Single(details.Changes, c => c.Property == nameof(Desk.Code));
        Assert.Equal("D01", code.OldValue);
        Assert.Equal(details.EntityLabel, code.NewValue);
        Assert.True(code.IsChanged);
        var name = Assert.Single(details.Changes, c => c.Property == nameof(Desk.Name));
        Assert.True(name.HasOld);
        Assert.Null(name.OldValue);
        Assert.Equal("Window seat", name.NewValue);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private static readonly Scope GlobalAdmin = new(true);

    private sealed record World(string Token, Guid SiteA, string SiteAName, Guid SiteB, string SiteBName, Guid DeskId);

    private async Task<World> ArrangeAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (a, _, desks) = TestData.AddSiteWithDesks(db, 1);
        var (b, _, _) = TestData.AddSiteWithDesks(db, 0);
        await db.SaveChangesAsync();
        return new World("AUDTEST" + TestData.UniqueSuffix(), a.Id, a.Name, b.Id, b.Name, desks[0].Id);
    }

    private static AuditEntry Entry(
        World world,
        string entityType,
        string entityId,
        string action,
        DateTimeOffset timestamp,
        Guid? siteId,
        string? oldValues = null,
        string? newValues = null,
        string? correlationId = null,
        string? username = null) => new()
        {
            Timestamp = timestamp,
            Username = username ?? $"DOMAIN\\{world.Token.ToLowerInvariant()}",
            EntityType = entityType,
            EntityId = entityId,
            Action = action,
            OldValues = oldValues,
            NewValues = newValues,
            SiteId = siteId,
            CorrelationId = correlationId,
        };

    private async Task AddAsync(params AuditEntry[] entries)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.AuditEntries.AddRange(entries);
        await db.SaveChangesAsync();
    }

    private (AuditQueries Queries, Microsoft.Extensions.DependencyInjection.AsyncServiceScope Scope) CreateQueries(IAccessScope viewer)
    {
        var (serviceScope, db) = factory.CreateDbContext();
        return (new AuditQueries(db, viewer, NullLogger<AuditQueries>.Instance), serviceScope);
    }

    private async Task<Application.Admin.Users.PagedResult<AuditListItem>> SearchAsync(IAccessScope viewer, AuditSearch search)
    {
        var (queries, scope) = CreateQueries(viewer);
        await using var _ = scope;
        var result = await queries.SearchAsync(search);
        Assert.Equal(AdminOutcome.Success, result.Outcome);
        return result.Value!;
    }

    private async Task<AdminResult<AuditDetails>> GetAsync(IAccessScope viewer, long id)
    {
        var (queries, scope) = CreateQueries(viewer);
        await using var _ = scope;
        return await queries.GetAsync(id);
    }

    private sealed class Scope(bool isGlobalAdmin, Guid[]? administered = null, Guid[]? managed = null) : IAccessScope
    {
        public bool IsGlobalAdmin { get; } = isGlobalAdmin;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = (administered ?? []).ToHashSet();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = (managed ?? []).ToHashSet();
    }
}
