using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Creating and renaming areas in the floor plan editor (T17i, ADR-045): new areas travel with the layout under a
/// temporary key (used by their rectangle and their new desks), are saved in the same transaction with the floor page's
/// rules (name required, unique on the floor ignoring case), audited, and only for those who may manage the floor's site.
/// </summary>
public partial class FloorPlanTests
{
    [Fact]
    public async Task SaveLayout_NewArea_WithItsRectangleAndNewDesks_IsCreatedInOneSave_Audited()
    {
        var site = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));
        var key = Guid.NewGuid();

        var page = await SaveLayoutAsync(client, site, AreaLayout(
            newAreas: [(key, "  Quiet zone ")],
            shapes: [(key, 0.1, 0.1, 0.4, 0.3)],
            newDesks: [(key, "Q01", 0.2, 0.2), (key, "Q02", 0.3, 0.2)]));

        Assert.Contains("Layout saved: 2 desks and 1 area on the plan. 1 area created, 2 desks created.", page, StringComparison.Ordinal);
        var area = await QueryAsync(db => db.Areas.AsNoTracking().SingleAsync(a => a.FloorId == site.FloorId && a.Name == "Quiet zone"));
        Assert.NotEqual(key, area.Id); // the key is only a placeholder
        Assert.True(area.IsActive);
        Assert.True(area.SortOrder > 0); // after the existing area

        var shape = await QueryAsync(db => db.FloorPlanAreas.AsNoTracking().SingleAsync(s => s.AreaId == area.Id));
        Assert.Equal((0.1, 0.1, 0.4, 0.3), (shape.X, shape.Y, shape.Width, shape.Height));
        var desks = await QueryAsync(db => db.Desks.AsNoTracking().Where(d => d.AreaId == area.Id).OrderBy(d => d.Code).Select(d => d.Code).ToListAsync());
        Assert.Equal(["Q01", "Q02"], desks);

        var audit = Assert.Single(await AuditAsync(area.Id));
        Assert.Equal(AuditActions.Created, audit.Action);
        Assert.Equal(site.SiteId, audit.SiteId);

        // After the reload the editor knows the area by its real id.
        Assert.Contains($"\"id\":\"{area.Id}\",\"name\":\"Quiet zone\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveLayout_RenamesAnAreaOfTheFloor_Audited()
    {
        var site = await NewSiteAsync(deskCount: 1);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var page = await SaveLayoutAsync(client, site, AreaLayout(renames: [(site.AreaId, "Window side")]));

        Assert.Contains("1 area renamed.", page, StringComparison.Ordinal);
        Assert.Equal("Window side", await QueryAsync(db => db.Areas.Where(a => a.Id == site.AreaId).Select(a => a.Name).SingleAsync()));
        Assert.Equal(AuditActions.Modified, (await AuditAsync(site.AreaId)).Last().Action);
    }

    [Fact]
    public async Task SaveLayout_RenameToTheSameName_ChangesNothing()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var name = await QueryAsync(db => db.Areas.Where(a => a.Id == site.AreaId).Select(a => a.Name).SingleAsync());
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));
        var auditBefore = (await AuditAsync(site.AreaId)).Count;

        var page = await SaveLayoutAsync(client, site, AreaLayout(renames: [(site.AreaId, name)]));

        Assert.DoesNotContain("renamed", page, StringComparison.Ordinal);
        Assert.Equal(auditBefore, (await AuditAsync(site.AreaId)).Count);
    }

    [Theory]
    [InlineData("", "New area: Enter a name.")]
    [InlineData("   ", "New area: Enter a name.")]
    [InlineData("TAKEN", "Each area on this floor needs its own name")]
    public async Task SaveLayout_NewArea_WithoutNameOrWithATakenName_IsRejected_NothingSaved(string name, string message)
    {
        var site = await NewSiteAsync(deskCount: 1);
        var taken = await QueryAsync(db => db.Areas.Where(a => a.Id == site.AreaId).Select(a => a.Name).SingleAsync());
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));
        var key = Guid.NewGuid();

        var page = await SaveLayoutAsync(client, site, AreaLayout(
            desks: [(site.DeskIds[0], 0.1, 0.1)],
            newAreas: [(key, name == "TAKEN" ? taken.ToUpperInvariant() : name)],
            newDesks: [(key, "N01", 0.2, 0.2)]));

        Assert.Contains(message, page, StringComparison.Ordinal);
        Assert.Equal(1, await QueryAsync(db => db.Areas.CountAsync(a => a.FloorId == site.FloorId)));
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.Code == "N01" && d.SiteId == site.SiteId)));
        Assert.False(await QueryAsync(db => db.FloorPlanDesks.AnyAsync(p => p.DeskId == site.DeskIds[0]))); // all or nothing
    }

    [Fact]
    public async Task SaveLayout_TwoNewAreasWithTheSameName_OrARenameOntoAnotherAreasName_AreRejected()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var secondAreaId = await AddAsync(db => Area.Create(site.FloorId, "Second"));
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var twoNew = await SaveLayoutAsync(client, site, AreaLayout(newAreas: [(Guid.NewGuid(), "Lab"), (Guid.NewGuid(), "lab")]));
        var renameClash = await SaveLayoutAsync(client, site, AreaLayout(renames: [(site.AreaId, "SECOND")]));

        Assert.Contains("Each area on this floor needs its own name: Lab is used more than once.", twoNew, StringComparison.Ordinal);
        Assert.Contains("Each area on this floor needs its own name", renameClash, StringComparison.Ordinal);
        Assert.Equal(2, await QueryAsync(db => db.Areas.CountAsync(a => a.FloorId == site.FloorId)));
        Assert.NotEqual("SECOND", await QueryAsync(db => db.Areas.Where(a => a.Id == site.AreaId).Select(a => a.Name).SingleAsync()));
        Assert.Equal("Second", await QueryAsync(db => db.Areas.Where(a => a.Id == secondAreaId).Select(a => a.Name).SingleAsync()));
    }

    [Fact]
    public async Task SaveLayout_SwappingTwoAreaNames_IsRejectedWithAHint_NothingChanged()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var first = await QueryAsync(db => db.Areas.Where(a => a.Id == site.AreaId).Select(a => a.Name).SingleAsync());
        var secondAreaId = await AddAsync(db => Area.Create(site.FloorId, "Second"));
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var page = await SaveLayoutAsync(client, site, AreaLayout(renames: [(site.AreaId, "Second"), (secondAreaId, first)]));

        Assert.Contains("is still the name of another area until this save.", page, StringComparison.Ordinal);
        Assert.Equal(first, await QueryAsync(db => db.Areas.Where(a => a.Id == site.AreaId).Select(a => a.Name).SingleAsync()));
        Assert.Equal("Second", await QueryAsync(db => db.Areas.Where(a => a.Id == secondAreaId).Select(a => a.Name).SingleAsync()));
    }

    [Fact]
    public async Task SaveLayout_RenamingAnAreaOfAnotherFloorOrSite_IsRejected()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var other = await NewSiteAsync(deskCount: 0);
        var otherFloorId = await AddAsync(db => Floor.Create(site.BuildingId, "Floor 2 " + TestData.UniqueSuffix()));
        var otherFloorAreaId = await AddAsync(db => Area.Create(otherFloorId, "Other floor area"));
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var foreignSite = await SaveLayoutAsync(client, site, AreaLayout(renames: [(other.AreaId, "Hijacked")]));
        var foreignFloor = await SaveLayoutAsync(client, site, AreaLayout(renames: [(otherFloorAreaId, "Hijacked")]));

        Assert.Contains("Only areas of this floor can be renamed here.", foreignSite, StringComparison.Ordinal);
        Assert.Contains("Only areas of this floor can be renamed here.", foreignFloor, StringComparison.Ordinal);
        Assert.False(await QueryAsync(db => db.Areas.AnyAsync(a => a.Name == "Hijacked")));
    }

    [Fact]
    public async Task SaveLayout_NewAreaKey_ThatIsAnExistingAreasId_IsRejected()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var other = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        // The key of another site's area must not let a rectangle or desks of this layout point at that area.
        var page = await SaveLayoutAsync(client, site, AreaLayout(
            newAreas: [(other.AreaId, "Sneaky")],
            shapes: [(other.AreaId, 0.1, 0.1, 0.2, 0.2)],
            newDesks: [(other.AreaId, "S01", 0.15, 0.15)]));

        Assert.Contains("A new area clashes with an existing one.", page, StringComparison.Ordinal);
        Assert.False(await QueryAsync(db => db.Areas.AnyAsync(a => a.Name == "Sneaky")));
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.Code == "S01")));
        Assert.False(await QueryAsync(db => db.FloorPlanAreas.AnyAsync(s => s.AreaId == other.AreaId)));
    }

    [Fact]
    public async Task SaveLayout_RectangleOrDeskForAnUnknownKey_IsRejected()
    {
        var site = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var shape = await SaveLayoutAsync(client, site, AreaLayout(shapes: [(Guid.NewGuid(), 0.1, 0.1, 0.2, 0.2)]));
        var desk = await SaveLayoutAsync(client, site, AreaLayout(newDesks: [(Guid.NewGuid(), "U01", 0.15, 0.15)]));

        Assert.Contains("not on this floor", shape, StringComparison.Ordinal);
        Assert.Contains("A new desk must be in an area of this floor.", desk, StringComparison.Ordinal);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.Code == "U01" && d.SiteId == site.SiteId)));
    }

    [Fact]
    public async Task SaveLayout_WithAreaChanges_IsForbiddenForOtherSitesAdmin_AndRegularUsers()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var other = await NewSiteAsync();
        using var admin = new PageClient(factory, site.Admin);
        await UploadAsync(admin, site, TestImages.Png(400, 300));
        var rowVersion = RowVersionOf(await admin.GetPageAsync(PlanPath(site)));
        var layout = AreaLayout(newAreas: [(Guid.NewGuid(), "Forbidden zone")], renames: [(site.AreaId, "Renamed by outsider")]);

        using var foreignAdmin = new PageClient(factory, other.Admin);
        var foreignToken = await foreignAdmin.GetPageAsync(PlanPath(other));
        var foreign = await foreignAdmin.PostAsync($"{PlanPath(site)}?handler=SaveLayout", foreignToken, ("layout", layout), ("rowVersion", rowVersion));
        using var user = new PageClient(factory, User);
        var userToken = await user.GetPageAsync("/");
        var regular = await user.PostAsync($"{PlanPath(site)}?handler=SaveLayout", userToken, ("layout", layout), ("rowVersion", rowVersion));

        Assert.Equal(HttpStatusCode.Forbidden, foreign.Status);
        Assert.Equal(HttpStatusCode.Forbidden, regular.Status);
        Assert.False(await QueryAsync(db => db.Areas.AnyAsync(a => a.Name == "Forbidden zone" || a.Name == "Renamed by outsider")));
    }

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task SaveLayout_BookingRolesOfTheSite_AreForbidden(AppRole role)
    {
        // Floor plans are location administration – Site Admin only since ADR-053.
        var site = await NewSiteAsync(deskCount: 0);
        var manager = await AddUserWithRoleAsync(u => UserRoleAssignment.GrantSiteRole(u, role, site.SiteId));
        using var admin = new PageClient(factory, site.Admin);
        await UploadAsync(admin, site, TestImages.Png(400, 300));
        var rowVersion = RowVersionOf(await admin.GetPageAsync(PlanPath(site)));
        using var client = new PageClient(factory, manager);
        var token = await client.GetPageAsync("/");

        var page = await client.GetAsync(PlanPath(site));
        var post = await client.PostAsync($"{PlanPath(site)}?handler=SaveLayout", token,
            ("layout", AreaLayout(newAreas: [(Guid.NewGuid(), "Managers corner")], renames: [(site.AreaId, "Entrance")])), ("rowVersion", rowVersion));

        Assert.Equal(HttpStatusCode.Forbidden, page.Status);
        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.False(await QueryAsync(db => db.Areas.AnyAsync(a => a.FloorId == site.FloorId && a.Name == "Managers corner")));
        Assert.False(await QueryAsync(db => db.Areas.AnyAsync(a => a.Id == site.AreaId && a.Name == "Entrance")));
    }

    [Fact]
    public async Task Editor_OffersNewArea_AndLinksEachAreaToItsPage()
    {
        var site = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var page = await client.GetPageAsync(PlanPath(site));

        Assert.Contains("data-testid=\"plan-new-area-button\"", page, StringComparison.Ordinal);
        Assert.Contains($"\"url\":\"/Admin/Sites/Areas/Details/{site.AreaId}\"", page, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"plan-minimap\"", page, StringComparison.Ordinal);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private static string AreaLayout(
        IEnumerable<(Guid Id, double X, double Y)>? desks = null,
        IEnumerable<(Guid Key, string Name)>? newAreas = null,
        IEnumerable<(Guid Id, string Name)>? renames = null,
        IEnumerable<(Guid Id, double X, double Y, double W, double H)>? shapes = null,
        IEnumerable<(Guid AreaId, string Code, double X, double Y)>? newDesks = null) =>
        JsonSerializer.Serialize(new
        {
            desks = (desks ?? []).Select(d => new { id = d.Id, x = d.X, y = d.Y }),
            areas = (shapes ?? []).Select(a => new { id = a.Id, x = a.X, y = a.Y, w = a.W, h = a.H }),
            newDesks = (newDesks ?? []).Select(d => new { areaId = d.AreaId, code = d.Code, x = d.X, y = d.Y }),
            deleteDesks = Array.Empty<Guid>(),
            deactivateDesks = Array.Empty<Guid>(),
            newAreas = (newAreas ?? []).Select(a => new { key = a.Key, name = a.Name }),
            renameAreas = (renames ?? []).Select(a => new { id = a.Id, name = a.Name }),
        });
}
