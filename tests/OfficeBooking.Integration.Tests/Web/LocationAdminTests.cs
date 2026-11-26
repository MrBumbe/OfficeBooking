using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Admin: sites &amp; buildings (T10) – role/scope rules (allowed + forbidden), validation, concurrency, audit.</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class LocationAdminTests(PostgresWebApplicationFactory factory)
{
    private const string User = "DOMAIN\\test.user1";
    private const string SiteAdminAlpha = "DOMAIN\\test.siteadmin.alpha";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    // ---- site list ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SiteList_IsForbiddenForRegularUser()
    {
        using var client = new PageClient(factory, User);

        var (status, _) = await client.GetAsync("/Admin/Sites");

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Fact]
    public async Task SiteList_SiteAdminSeesOnlyOwnSites_AndCannotCreate()
    {
        using var client = new PageClient(factory, SiteAdminAlpha);

        var html = await client.GetPageAsync("/Admin/Sites");

        Assert.Contains(">Site Alpha<", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">Site Beta<", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"site-create\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SiteList_GlobalAdminSeesAllSites_AndCanCreate()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync("/Admin/Sites");

        Assert.Contains(">Site Alpha<", html, StringComparison.Ordinal);
        Assert.Contains(">Site Beta<", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"site-create\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SiteList_HidesInactiveSitesUnlessRequested()
    {
        var (siteId, _) = await NewSiteWithAdminAsync();
        var name = await SiteNameAsync(siteId);
        using var client = new PageClient(factory, GlobalAdmin);
        var details = await client.GetPageAsync($"/Admin/Sites/Details/{siteId}");
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"/Admin/Sites/Details/{siteId}?handler=Deactivate", details)).Status);

        Assert.DoesNotContain(name, await client.GetPageAsync("/Admin/Sites"), StringComparison.Ordinal);
        Assert.Contains(name, await client.GetPageAsync("/Admin/Sites?showInactive=true"), StringComparison.Ordinal);
    }

    // ---- create site (Global Admin only) ---------------------------------------------------------------------------

    [Fact]
    public async Task CreateSite_GlobalAdmin_CreatesNormalizedSiteAndAuditEntry()
    {
        using var client = new PageClient(factory, GlobalAdmin);
        var form = await client.GetPageAsync("/Admin/Sites/Create");
        Assert.Contains("Europe/Stockholm", form, StringComparison.Ordinal); // time zone picker offers IANA city zones
        var suffix = TestData.UniqueSuffix();

        var post = await client.PostAsync("/Admin/Sites/Create", form,
            ("Input.Name", $"  Site {suffix} "), ("Input.Code", $"n{suffix}"), ("Input.TimeZoneId", "Europe/Stockholm"),
            ("Input.Address", "1 Example Street"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        var site = await FindSiteAsync(s => s.Code == "N" + suffix);
        Assert.NotNull(site);
        Assert.Equal($"Site {suffix}", site.Name);
        Assert.Equal($"/Admin/Sites/Details/{site.Id}", post.Location);

        var audit = Assert.Single(await AuditAsync(site.Id));
        Assert.Equal(AuditActions.Created, audit.Action);
        Assert.Equal(site.Id, audit.SiteId);
        Assert.Equal(GlobalAdmin, audit.Username);
    }

    [Fact]
    public async Task CreateSite_IsForbiddenForSiteAdmin()
    {
        using var client = new PageClient(factory, SiteAdminAlpha);
        var (getStatus, _) = await client.GetAsync("/Admin/Sites/Create");
        var tokenSource = await client.GetPageAsync("/Admin/Sites/Details/" + await SiteIdAsync("ALPHA"));
        var suffix = TestData.UniqueSuffix();

        var post = await client.PostAsync("/Admin/Sites/Create", tokenSource,
            ("Input.Name", $"Site {suffix}"), ("Input.Code", $"F{suffix}"), ("Input.TimeZoneId", "Europe/Stockholm"));

        Assert.Equal(HttpStatusCode.Forbidden, getStatus);
        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.Null(await FindSiteAsync(s => s.Code == "F" + suffix));
    }

    [Theory]
    [InlineData("alpha", null, "Another site already uses this code.")]         // case-insensitive duplicate code
    [InlineData(null, "SITE ALPHA", "Another site already has this name.")]    // case-insensitive duplicate name
    [InlineData("AB CD", null, "The code must not contain spaces.")]
    public async Task CreateSite_RejectsDuplicatesAndInvalidCodes(string? code, string? name, string expectedError)
    {
        using var client = new PageClient(factory, GlobalAdmin);
        var form = await client.GetPageAsync("/Admin/Sites/Create");
        var suffix = TestData.UniqueSuffix();

        var post = await client.PostAsync("/Admin/Sites/Create", form,
            ("Input.Name", name ?? $"Site {suffix}"), ("Input.Code", code ?? $"D{suffix}"), ("Input.TimeZoneId", "Europe/Stockholm"));

        Assert.Equal(HttpStatusCode.OK, post.Status);
        Assert.Contains(expectedError, post.Html, StringComparison.Ordinal);
        Assert.Contains("field-validation-error", post.Html, StringComparison.Ordinal);
        Assert.Null(await FindSiteAsync(s => s.Code == "D" + suffix || s.Name == $"Site {suffix}"));
    }

    [Fact]
    public async Task CreateSite_RejectsUnknownTimeZone()
    {
        using var client = new PageClient(factory, GlobalAdmin);
        var form = await client.GetPageAsync("/Admin/Sites/Create");
        var suffix = TestData.UniqueSuffix();

        var post = await client.PostAsync("/Admin/Sites/Create", form,
            ("Input.Name", $"Site {suffix}"), ("Input.Code", $"Z{suffix}"), ("Input.TimeZoneId", "Mars/Olympus_Mons"));

        Assert.Equal(HttpStatusCode.OK, post.Status);
        Assert.Contains("is not a known IANA time zone id", post.Html, StringComparison.Ordinal);
        Assert.Null(await FindSiteAsync(s => s.Code == "Z" + suffix));
    }

    // ---- edit site ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EditSite_SiteAdminOfSite_SavesAndAudits()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        using var client = new PageClient(factory, admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Edit/{siteId}");
        var suffix = TestData.UniqueSuffix();

        var post = await client.PostAsync($"/Admin/Sites/Edit/{siteId}", form,
            ("Input.Name", $"Renamed {suffix}"), ("Input.Code", $"R{suffix}"), ("Input.TimeZoneId", "America/New_York"),
            ("Input.Address", ""), ("RowVersion", PageClient.RowVersionIn(form)));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        var site = await FindSiteAsync(s => s.Id == siteId);
        Assert.Equal($"Renamed {suffix}", site!.Name);
        Assert.Equal("America/New_York", site.TimeZoneId);
        var audit = (await AuditAsync(siteId)).Last();
        Assert.Equal(AuditActions.Modified, audit.Action);
        Assert.Equal(admin, audit.Username);
        Assert.Contains("America/New_York", audit.NewValues, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EditSite_PrivacySetting_SiteAdminCanHideNames_SiteManagerCannot()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        string manager;
        await using (var arrange = factory.CreateDbContext().Scope)
        {
            var db = arrange.ServiceProvider.GetRequiredService<Infrastructure.Persistence.AppDbContext>();
            var user = TestData.AddUser(db);
            db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteManager(user.Id, siteId));
            await db.SaveChangesAsync();
            manager = user.DomainUsername;
        }

        var site = await FindSiteAsync(s => s.Id == siteId);
        Assert.True(site!.ShowBookedBy); // default for new sites

        // Forbidden: the site's manager may not change site settings (ADR-032).
        using (var managerClient = new PageClient(factory, manager))
        {
            var (getStatus, _) = await managerClient.GetAsync($"/Admin/Sites/Edit/{siteId}");
            Assert.Equal(HttpStatusCode.Forbidden, getStatus);
        }

        using var client = new PageClient(factory, admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Edit/{siteId}");
        Assert.Contains("data-testid=\"site-show-booked-by\"", form, StringComparison.Ordinal);

        // An unchecked checkbox posts only the hidden "false" field.
        var post = await client.PostAsync($"/Admin/Sites/Edit/{siteId}", form,
            ("Input.Name", site.Name), ("Input.Code", site.Code), ("Input.TimeZoneId", site.TimeZoneId),
            ("Input.ShowBookedBy", "false"), ("RowVersion", PageClient.RowVersionIn(form)));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.False((await FindSiteAsync(s => s.Id == siteId))!.ShowBookedBy);
        Assert.Contains("\"ShowBookedBy\": false", (await AuditAsync(siteId)).Last().NewValues, StringComparison.Ordinal);
        var details = await client.GetPageAsync($"/Admin/Sites/Details/{siteId}");
        Assert.Contains("Hidden from users", details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EditSite_DeskLabelSetting_SiteAdminCanTurnItOn_OtherSitesAdminCannot()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        var site = await FindSiteAsync(s => s.Id == siteId);
        Assert.False(site!.ShowDeskLabelsOnPlan); // default for new sites (T17e)

        // Forbidden: an admin of another site may neither open the form nor post it.
        var (_, otherAdmin) = await NewSiteWithAdminAsync();
        using (var other = new PageClient(factory, otherAdmin))
        {
            var (getStatus, _) = await other.GetAsync($"/Admin/Sites/Edit/{siteId}");
            Assert.Equal(HttpStatusCode.Forbidden, getStatus);
        }

        using var client = new PageClient(factory, admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Edit/{siteId}");
        Assert.Contains("data-testid=\"site-show-desk-labels\"", form, StringComparison.Ordinal);

        var post = await client.PostAsync($"/Admin/Sites/Edit/{siteId}", form,
            ("Input.Name", site.Name), ("Input.Code", site.Code), ("Input.TimeZoneId", site.TimeZoneId),
            ("Input.ShowBookedBy", "true"), ("Input.ShowDeskLabelsOnPlan", "true"), ("RowVersion", PageClient.RowVersionIn(form)));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.True((await FindSiteAsync(s => s.Id == siteId))!.ShowDeskLabelsOnPlan);
        Assert.Contains("\"ShowDeskLabelsOnPlan\": true", (await AuditAsync(siteId)).Last().NewValues, StringComparison.Ordinal);
        var details = await client.GetPageAsync($"/Admin/Sites/Details/{siteId}");
        Assert.Contains("data-testid=\"site-desk-labels\">Shown<", details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EditSite_DeskFillSetting_SiteAdminCanChooseSolid_SiteManagerCannot_UnknownValueRejected()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        string manager;
        await using (var arrange = factory.CreateDbContext().Scope)
        {
            var db = arrange.ServiceProvider.GetRequiredService<Infrastructure.Persistence.AppDbContext>();
            var user = TestData.AddUser(db);
            db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteManager(user.Id, siteId));
            await db.SaveChangesAsync();
            manager = user.DomainUsername;
        }

        var site = await FindSiteAsync(s => s.Id == siteId);
        Assert.Equal(PlanDeskFill.Translucent, site!.PlanDeskFill); // default for new sites (T17g)

        // Forbidden: the site's manager may neither open the site form nor post it (ADR-032).
        using (var managerClient = new PageClient(factory, manager))
        {
            var (getStatus, _) = await managerClient.GetAsync($"/Admin/Sites/Edit/{siteId}");
            Assert.Equal(HttpStatusCode.Forbidden, getStatus);
            var tokenPage = await managerClient.GetPageAsync($"/Admin/Sites/{siteId}/Equipment");
            var forbidden = await managerClient.PostAsync($"/Admin/Sites/Edit/{siteId}", tokenPage,
                ("Input.Name", site.Name), ("Input.Code", site.Code), ("Input.TimeZoneId", site.TimeZoneId),
                ("Input.ShowBookedBy", "true"), ("Input.PlanDeskFill", "Solid"), ("RowVersion", "1"));
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.Status);
        }

        Assert.Equal(PlanDeskFill.Translucent, (await FindSiteAsync(s => s.Id == siteId))!.PlanDeskFill);

        using var client = new PageClient(factory, admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Edit/{siteId}");
        Assert.Contains("data-testid=\"site-desk-fill-solid\"", form, StringComparison.Ordinal);

        var invalid = await client.PostAsync($"/Admin/Sites/Edit/{siteId}", form,
            ("Input.Name", site.Name), ("Input.Code", site.Code), ("Input.TimeZoneId", site.TimeZoneId),
            ("Input.ShowBookedBy", "true"), ("Input.PlanDeskFill", "Purple"), ("RowVersion", PageClient.RowVersionIn(form)));
        Assert.Equal(HttpStatusCode.OK, invalid.Status); // form shown again with an error
        Assert.Equal(PlanDeskFill.Translucent, (await FindSiteAsync(s => s.Id == siteId))!.PlanDeskFill);

        var post = await client.PostAsync($"/Admin/Sites/Edit/{siteId}", form,
            ("Input.Name", site.Name), ("Input.Code", site.Code), ("Input.TimeZoneId", site.TimeZoneId),
            ("Input.ShowBookedBy", "true"), ("Input.PlanDeskFill", "Solid"), ("RowVersion", PageClient.RowVersionIn(form)));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal(PlanDeskFill.Solid, (await FindSiteAsync(s => s.Id == siteId))!.PlanDeskFill);
        Assert.Contains("\"PlanDeskFill\": \"Solid\"", (await AuditAsync(siteId)).Last().NewValues, StringComparison.Ordinal);
        var details = await client.GetPageAsync($"/Admin/Sites/Details/{siteId}");
        Assert.Contains("data-testid=\"site-desk-fill\">Solid colour<", details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EditSite_IsForbiddenForSiteAdminOfAnotherSite()
    {
        var betaId = await SiteIdAsync("BETA");
        using var client = new PageClient(factory, SiteAdminAlpha);
        var (getStatus, _) = await client.GetAsync($"/Admin/Sites/Edit/{betaId}");
        var tokenSource = await client.GetPageAsync("/Admin/Sites/Edit/" + await SiteIdAsync("ALPHA"));

        var post = await client.PostAsync($"/Admin/Sites/Edit/{betaId}", tokenSource,
            ("Input.Name", "Hijacked"), ("Input.Code", "HIJACK"), ("Input.TimeZoneId", "Europe/Stockholm"),
            ("RowVersion", PageClient.RowVersionIn(tokenSource)));

        Assert.Equal(HttpStatusCode.Forbidden, getStatus);
        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.Equal("Site Beta", (await FindSiteAsync(s => s.Id == betaId))!.Name);
    }

    [Fact]
    public async Task EditSite_WithStaleRowVersion_ShowsConflictAndKeepsNewerChange()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        using var client = new PageClient(factory, admin);
        var staleForm = await client.GetPageAsync($"/Admin/Sites/Edit/{siteId}");
        var original = await FindSiteAsync(s => s.Id == siteId);

        // Someone else saves first.
        var first = await client.PostAsync($"/Admin/Sites/Edit/{siteId}", staleForm,
            ("Input.Name", original!.Name + " first"), ("Input.Code", original.Code), ("Input.TimeZoneId", original.TimeZoneId),
            ("RowVersion", PageClient.RowVersionIn(staleForm)));
        Assert.Equal(HttpStatusCode.Redirect, first.Status);

        var second = await client.PostAsync($"/Admin/Sites/Edit/{siteId}", staleForm,
            ("Input.Name", original.Name + " second"), ("Input.Code", original.Code), ("Input.TimeZoneId", original.TimeZoneId),
            ("RowVersion", PageClient.RowVersionIn(staleForm)));

        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Contains("Someone else changed this item", second.Html, StringComparison.Ordinal);
        Assert.Equal(original.Name + " first", (await FindSiteAsync(s => s.Id == siteId))!.Name);
    }

    [Fact]
    public async Task SiteDetails_UnknownSite_IsNotFound()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        var (status, _) = await client.GetAsync($"/Admin/Sites/Details/{Guid.CreateVersion7()}");

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    // ---- deactivate / reactivate site ------------------------------------------------------------------------------

    [Fact]
    public async Task DeactivateAndReactivateSite_SiteAdminOfSite_IsAudited()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        using var client = new PageClient(factory, admin);
        var details = await client.GetPageAsync($"/Admin/Sites/Details/{siteId}");

        var deactivate = await client.PostAsync($"/Admin/Sites/Details/{siteId}?handler=Deactivate", details);
        Assert.Equal(HttpStatusCode.Redirect, deactivate.Status);
        Assert.False((await FindSiteAsync(s => s.Id == siteId))!.IsActive);

        // Site Admins keep their scope on a deactivated site (ADR-024) and can reactivate it.
        var inactiveDetails = await client.GetPageAsync($"/Admin/Sites/Details/{siteId}");
        Assert.Contains("data-testid=\"site-inactive\"", inactiveDetails, StringComparison.Ordinal);
        var reactivate = await client.PostAsync($"/Admin/Sites/Details/{siteId}?handler=Reactivate", inactiveDetails);
        Assert.Equal(HttpStatusCode.Redirect, reactivate.Status);
        Assert.True((await FindSiteAsync(s => s.Id == siteId))!.IsActive);

        var actions = (await AuditAsync(siteId)).Select(a => a.Action).ToList();
        Assert.Equal([AuditActions.Created, AuditActions.Deactivated, AuditActions.Reactivated], actions);
    }

    [Fact]
    public async Task DeactivateSite_IsForbiddenForSiteAdminOfAnotherSite()
    {
        var betaId = await SiteIdAsync("BETA");
        using var client = new PageClient(factory, SiteAdminAlpha);
        var tokenSource = await client.GetPageAsync("/Admin/Sites/Details/" + await SiteIdAsync("ALPHA"));

        var post = await client.PostAsync($"/Admin/Sites/Details/{betaId}?handler=Deactivate", tokenSource);

        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.True((await FindSiteAsync(s => s.Id == betaId))!.IsActive);
    }

    // ---- buildings ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateBuilding_SiteAdminOfSite_CreatesAuditedBuilding_AndRejectsDuplicateName()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        using var client = new PageClient(factory, admin);
        var form = await client.GetPageAsync($"/Admin/Sites/{siteId}/Buildings/Create");

        var post = await client.PostAsync($"/Admin/Sites/{siteId}/Buildings/Create", form,
            ("Input.Name", "North Wing"), ("Input.SortOrder", "20"));
        var duplicate = await client.PostAsync($"/Admin/Sites/{siteId}/Buildings/Create", form,
            ("Input.Name", "north wing"), ("Input.SortOrder", "30"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal($"/Admin/Sites/Details/{siteId}", post.Location);
        Assert.Equal(HttpStatusCode.OK, duplicate.Status);
        Assert.Contains("Another building on this site already has this name.", duplicate.Html, StringComparison.Ordinal);

        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var building = await db.Buildings.AsNoTracking().SingleAsync(b => b.SiteId == siteId && b.Name == "North Wing");
        Assert.Equal(20, building.SortOrder);
        var audit = Assert.Single(await AuditAsync(building.Id));
        Assert.Equal(AuditActions.Created, audit.Action);
        Assert.Equal(siteId, audit.SiteId);
    }

    [Fact]
    public async Task CreateBuilding_IsForbiddenOnAnotherSite()
    {
        var betaId = await SiteIdAsync("BETA");
        using var client = new PageClient(factory, SiteAdminAlpha);
        var (getStatus, _) = await client.GetAsync($"/Admin/Sites/{betaId}/Buildings/Create");
        var tokenSource = await client.GetPageAsync($"/Admin/Sites/{await SiteIdAsync("ALPHA")}/Buildings/Create");
        var name = "Intruder " + TestData.UniqueSuffix();

        var post = await client.PostAsync($"/Admin/Sites/{betaId}/Buildings/Create", tokenSource,
            ("Input.Name", name), ("Input.SortOrder", "0"));

        Assert.Equal(HttpStatusCode.Forbidden, getStatus);
        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        Assert.False(await db.Buildings.AnyAsync(b => b.Name == name));
    }

    [Fact]
    public async Task EditBuilding_SiteAdminOfSite_Saves_ButIsForbiddenForBuildingOfAnotherSite()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        var (otherSiteId, _) = await NewSiteWithAdminAsync();
        var ownBuilding = await BuildingIdAsync(siteId);
        var foreignBuilding = await BuildingIdAsync(otherSiteId);
        using var client = new PageClient(factory, admin);

        var form = await client.GetPageAsync($"/Admin/Sites/Buildings/Edit/{ownBuilding}");
        var post = await client.PostAsync($"/Admin/Sites/Buildings/Edit/{ownBuilding}", form,
            ("Input.Name", "Main House"), ("Input.SortOrder", "5"), ("RowVersion", PageClient.RowVersionIn(form)));
        var (foreignGet, _) = await client.GetAsync($"/Admin/Sites/Buildings/Edit/{foreignBuilding}");
        var foreignPost = await client.PostAsync($"/Admin/Sites/Buildings/Edit/{foreignBuilding}", form,
            ("Input.Name", "Hijacked"), ("Input.SortOrder", "5"), ("RowVersion", PageClient.RowVersionIn(form)));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal(HttpStatusCode.Forbidden, foreignGet);
        Assert.Equal(HttpStatusCode.Forbidden, foreignPost.Status);
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        Assert.Equal("Main House", (await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == ownBuilding)).Name);
        Assert.Equal("Building", (await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == foreignBuilding)).Name);
        Assert.Equal(AuditActions.Modified, (await AuditAsync(ownBuilding)).Last().Action);
    }

    [Fact]
    public async Task DeactivateBuilding_OwnSite_IsAudited_ForeignBuildingViaOwnSiteRoute_IsRejected()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        var (otherSiteId, _) = await NewSiteWithAdminAsync();
        var ownBuilding = await BuildingIdAsync(siteId);
        var foreignBuilding = await BuildingIdAsync(otherSiteId);
        using var client = new PageClient(factory, admin);
        var details = await client.GetPageAsync($"/Admin/Sites/Details/{siteId}");

        var own = await client.PostAsync($"/Admin/Sites/Details/{siteId}?handler=DeactivateBuilding&buildingId={ownBuilding}", details);
        var foreign = await client.PostAsync($"/Admin/Sites/Details/{siteId}?handler=DeactivateBuilding&buildingId={foreignBuilding}", details);

        Assert.Equal(HttpStatusCode.Redirect, own.Status);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.Status);
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        Assert.False((await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == ownBuilding)).IsActive);
        Assert.True((await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == foreignBuilding)).IsActive);
        Assert.Equal(AuditActions.Deactivated, (await AuditAsync(ownBuilding)).Last().Action);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    /// <summary>A fresh site (with one building "Building") and a new user who is Site Admin of only that site.</summary>
    private async Task<(Guid SiteId, string AdminUsername)> NewSiteWithAdminAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, _) = TestData.AddSiteWithDesks(db, deskCount: 0);
        var user = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteAdmin(user.Id, site.Id));
        await db.SaveChangesAsync();
        return (site.Id, user.DomainUsername);
    }

    private async Task<Site?> FindSiteAsync(System.Linq.Expressions.Expression<Func<Site, bool>> predicate)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.Sites.AsNoTracking().SingleOrDefaultAsync(predicate);
    }

    private async Task<string> SiteNameAsync(Guid siteId) => (await FindSiteAsync(s => s.Id == siteId))!.Name;

    private async Task<Guid> SiteIdAsync(string code) => (await FindSiteAsync(s => s.Code == code))!.Id;

    private async Task<Guid> BuildingIdAsync(Guid siteId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.Buildings.Where(b => b.SiteId == siteId).Select(b => b.Id).SingleAsync();
    }

    private async Task<List<AuditEntry>> AuditAsync(Guid entityId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var id = entityId.ToString();
        return await db.AuditEntries.AsNoTracking().Where(e => e.EntityId == id).OrderBy(e => e.Id).ToListAsync();
    }
}
