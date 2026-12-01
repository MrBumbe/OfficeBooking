using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Creating, copying and deleting desks in the floor plan editor (T17h, ADR-043): the desk changes travel with the
/// layout and are saved in the same transaction with the area pages' rules (code unique per site, area of this floor,
/// booked desks only deactivated), audited, and only for those who may manage the floor's site.
/// </summary>
public partial class FloorPlanTests
{
    [Fact]
    public async Task SaveLayout_NewDesks_AreCreatedAndPlaced_InOneSave_Audited()
    {
        var site = await NewSiteAsync(deskCount: 1);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var page = await SaveLayoutAsync(client, site, EditorLayout(
            desks: [(site.DeskIds[0], 0.1, 0.1)],
            newDesks: [(site.AreaId, "d02", 0.3, 0.4, null, null, null), (site.AreaId, "D03", 0.5, 0.4, 0.06, 0.03, 90.0)]));

        Assert.Contains("Layout saved: 3 desks and 0 areas on the plan. 2 desks created.", page, StringComparison.Ordinal);
        var created = await QueryAsync(db => db.Desks.AsNoTracking()
            .Where(d => d.AreaId == site.AreaId && d.Code != "D01").OrderBy(d => d.Code).ToListAsync());
        Assert.Equal(["D02", "D03"], created.Select(d => d.Code));
        Assert.All(created, d => Assert.Equal(site.SiteId, d.SiteId));
        Assert.All(created, d => Assert.True(d.CanBeBooked));

        var dot = await QueryAsync(db => db.FloorPlanDesks.AsNoTracking().SingleAsync(p => p.DeskId == created[0].Id));
        var shape = await QueryAsync(db => db.FloorPlanDesks.AsNoTracking().SingleAsync(p => p.DeskId == created[1].Id));
        Assert.Equal((0.3, 0.4, false), (dot.X, dot.Y, dot.HasShape));
        Assert.Equal((0.06, 0.03, 90d), (shape.Width!.Value, shape.Height!.Value, shape.Rotation));

        var deskAudit = await AuditAsync(created[1].Id);
        Assert.Equal(AuditActions.Created, Assert.Single(deskAudit).Action);
        Assert.Equal(site.SiteId, deskAudit[0].SiteId);
        Assert.Equal(AuditActions.Created, Assert.Single(await AuditAsync(shape.Id)).Action);

        // The editor shows them as saved desks (real ids) after the reload.
        Assert.Contains($"\"id\":\"{created[1].Id}\",\"code\":\"D03\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Editor_ListsTheSitesDeskCodes_AndWhichDesksWereBooked()
    {
        var site = await NewSiteAsync(deskCount: 2);
        await AddBookingAsync(site.DeskIds[1]);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var page = await client.GetPageAsync(PlanPath(site));

        Assert.Contains("\"siteCodes\":[\"D01\",\"D02\"]", page, StringComparison.Ordinal);
        Assert.Contains($"\"id\":\"{site.DeskIds[0]}\"", page, StringComparison.Ordinal);
        Assert.Matches($"\"id\":\"{site.DeskIds[1]}\"[^}}]*\"booked\":true", page);
        Assert.Matches($"\"id\":\"{site.DeskIds[0]}\"[^}}]*\"booked\":false", page);
        Assert.Contains("data-testid=\"plan-add-toggle\"", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("D01", "already used on this site: D01")]
    [InlineData("", "New desk: Code is required.")]
    [InlineData("D 9", "must not contain whitespace")]
    public async Task SaveLayout_NewDesk_WithTakenOrInvalidCode_IsRejected_NothingSaved(string code, string message)
    {
        var site = await NewSiteAsync(deskCount: 1);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var page = await SaveLayoutAsync(client, site, EditorLayout(
            desks: [(site.DeskIds[0], 0.1, 0.1)],
            newDesks: [(site.AreaId, code, 0.3, 0.4, null, null, null)]));

        Assert.Contains(message, page, StringComparison.Ordinal);
        Assert.Equal(1, await QueryAsync(db => db.Desks.CountAsync(d => d.SiteId == site.SiteId)));
        Assert.False(await QueryAsync(db => db.FloorPlanDesks.AnyAsync(p => p.DeskId == site.DeskIds[0]))); // all or nothing
    }

    [Fact]
    public async Task SaveLayout_TwoNewDesksWithTheSameCode_AreRejected()
    {
        var site = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var page = await SaveLayoutAsync(client, site, EditorLayout(
            newDesks: [(site.AreaId, "X01", 0.3, 0.4, null, null, null), (site.AreaId, "x01", 0.5, 0.4, null, null, null)]));

        Assert.Contains("Each new desk needs its own code: X01 is used more than once.", page, StringComparison.Ordinal);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.SiteId == site.SiteId)));
    }

    [Fact]
    public async Task SaveLayout_NewDesk_InAnAreaOfAnotherSiteOrFloor_IsRejected()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var other = await NewSiteAsync(deskCount: 0);
        var otherFloorId = await AddAsync(db => Floor.Create(site.BuildingId, "Floor 2 " + TestData.UniqueSuffix()));
        var otherFloorAreaId = await AddAsync(db => Area.Create(otherFloorId, "Other floor area"));
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var foreignSite = await SaveLayoutAsync(client, site, EditorLayout(newDesks: [(other.AreaId, "Z01", 0.3, 0.4, null, null, null)]));
        var foreignFloor = await SaveLayoutAsync(client, site, EditorLayout(newDesks: [(otherFloorAreaId, "Z02", 0.3, 0.4, null, null, null)]));

        Assert.Contains("A new desk must be in an area of this floor.", foreignSite, StringComparison.Ordinal);
        Assert.Contains("A new desk must be in an area of this floor.", foreignFloor, StringComparison.Ordinal);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.AreaId == other.AreaId || d.AreaId == otherFloorAreaId)));
    }

    [Fact]
    public async Task SaveLayout_WithDeskChanges_IsForbiddenForOtherSitesAdmin_AndRegularUsers()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var other = await NewSiteAsync();
        using var admin = new PageClient(factory, site.Admin);
        await UploadAsync(admin, site, TestImages.Png(400, 300));
        var rowVersion = RowVersionOf(await admin.GetPageAsync(PlanPath(site)));
        var layout = EditorLayout(newDesks: [(site.AreaId, "F01", 0.3, 0.4, null, null, null)], deleteDesks: [site.DeskIds[0]]);

        using var foreignAdmin = new PageClient(factory, other.Admin);
        var foreignToken = await foreignAdmin.GetPageAsync(PlanPath(other));
        var foreign = await foreignAdmin.PostAsync($"{PlanPath(site)}?handler=SaveLayout", foreignToken, ("layout", layout), ("rowVersion", rowVersion));
        using var user = new PageClient(factory, User);
        var userToken = await user.GetPageAsync("/");
        var regular = await user.PostAsync($"{PlanPath(site)}?handler=SaveLayout", userToken, ("layout", layout), ("rowVersion", rowVersion));

        Assert.Equal(HttpStatusCode.Forbidden, foreign.Status);
        Assert.Equal(HttpStatusCode.Forbidden, regular.Status);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.SiteId == site.SiteId && d.Code == "F01")));
        Assert.True(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == site.DeskIds[0])));
    }

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task SaveLayout_BookingRolesOfTheSite_MayNotCreateOrDeleteDesks(AppRole role)
    {
        // Floor plans are location administration – Site Admin only since ADR-053.
        var site = await NewSiteAsync(deskCount: 1);
        var manager = await AddUserWithRoleAsync(u => UserRoleAssignment.GrantSiteRole(u, role, site.SiteId));
        using var admin = new PageClient(factory, site.Admin);
        await UploadAsync(admin, site, TestImages.Png(400, 300));
        var rowVersion = RowVersionOf(await admin.GetPageAsync(PlanPath(site)));
        using var client = new PageClient(factory, manager);
        var token = await client.GetPageAsync("/");

        var post = await client.PostAsync($"{PlanPath(site)}?handler=SaveLayout", token,
            ("layout", EditorLayout(newDesks: [(site.AreaId, "M01", 0.3, 0.4, null, null, null)], deleteDesks: [site.DeskIds[0]])),
            ("rowVersion", rowVersion));

        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.SiteId == site.SiteId && d.Code == "M01")));
        Assert.True(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == site.DeskIds[0])));
    }

    [Fact]
    public async Task SaveLayout_DeletesANeverBookedDesk_WithItsPlacementAndEquipment_Audited()
    {
        var site = await NewSiteAsync(deskCount: 2);
        var tagId = await AddAsync(db => EquipmentTag.Create(site.SiteId, "Dual monitors"));
        await AddAsync(db => DeskEquipment.Create(site.DeskIds[0], tagId));
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));
        await SaveLayoutAsync(client, site, Layout(desks: [(site.DeskIds[0], 0.1, 0.1), (site.DeskIds[1], 0.2, 0.2)]));

        var page = await SaveLayoutAsync(client, site, EditorLayout(desks: [(site.DeskIds[1], 0.2, 0.2)], deleteDesks: [site.DeskIds[0]]));

        Assert.Contains("Layout saved: 1 desk and 0 areas on the plan. 1 desk deleted.", page, StringComparison.Ordinal);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == site.DeskIds[0])));
        Assert.False(await QueryAsync(db => db.FloorPlanDesks.AnyAsync(p => p.DeskId == site.DeskIds[0])));
        Assert.False(await QueryAsync(db => db.DeskEquipment.AnyAsync(e => e.DeskId == site.DeskIds[0])));
        Assert.Equal(AuditActions.Deleted, (await AuditAsync(site.DeskIds[0])).Last().Action);
    }

    [Fact]
    public async Task SaveLayout_BookedDesk_CannotBeDeleted_OnlyDeactivated_BookingsAndPlaceKept()
    {
        var site = await NewSiteAsync(deskCount: 2);
        await AddBookingAsync(site.DeskIds[0]);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));
        await SaveLayoutAsync(client, site, Layout(desks: [(site.DeskIds[0], 0.1, 0.1)]));

        var delete = await SaveLayoutAsync(client, site, EditorLayout(deleteDesks: [site.DeskIds[0]]));

        Assert.Contains("Desks with bookings cannot be deleted (bookings are kept forever): D01. Deactivate them instead.", delete, StringComparison.Ordinal);
        Assert.True(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == site.DeskIds[0] && d.IsActive)));
        Assert.True(await QueryAsync(db => db.FloorPlanDesks.AnyAsync(p => p.DeskId == site.DeskIds[0])));

        var deactivate = await SaveLayoutAsync(client, site, EditorLayout(desks: [(site.DeskIds[0], 0.1, 0.1)], deactivateDesks: [site.DeskIds[0]]));

        Assert.Contains("1 desk deactivated.", deactivate, StringComparison.Ordinal);
        var desk = await QueryAsync(db => db.Desks.AsNoTracking().SingleAsync(d => d.Id == site.DeskIds[0]));
        Assert.False(desk.IsActive);
        Assert.NotNull(desk.DeactivatedAt);
        Assert.True(await QueryAsync(db => db.Bookings.AnyAsync(b => b.DeskId == site.DeskIds[0])));
        Assert.True(await QueryAsync(db => db.FloorPlanDesks.AnyAsync(p => p.DeskId == site.DeskIds[0])));
        Assert.Equal(AuditActions.Deactivated, (await AuditAsync(site.DeskIds[0])).Last().Action);
    }

    [Fact]
    public async Task SaveLayout_DeskToDeleteStillOnThePlan_OrOfAnotherFloor_IsRejected()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var other = await NewSiteAsync(deskCount: 1);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var stillPlaced = await SaveLayoutAsync(client, site, EditorLayout(desks: [(site.DeskIds[0], 0.1, 0.1)], deleteDesks: [site.DeskIds[0]]));
        var foreign = await SaveLayoutAsync(client, site, EditorLayout(deleteDesks: [other.DeskIds[0]]));
        var foreignDeactivate = await SaveLayoutAsync(client, site, EditorLayout(deactivateDesks: [other.DeskIds[0]]));

        Assert.Contains("A desk that is deleted cannot stay on the plan.", stillPlaced, StringComparison.Ordinal);
        Assert.Contains("not on this floor", foreign, StringComparison.Ordinal);
        Assert.Contains("not on this floor", foreignDeactivate, StringComparison.Ordinal);
        Assert.True(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == site.DeskIds[0])));
        Assert.True(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == other.DeskIds[0] && d.IsActive)));
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private static string EditorLayout(
        IEnumerable<(Guid Id, double X, double Y)>? desks = null,
        IEnumerable<(Guid AreaId, string Code, double X, double Y, double? W, double? H, double? R)>? newDesks = null,
        IEnumerable<Guid>? deleteDesks = null,
        IEnumerable<Guid>? deactivateDesks = null) =>
        JsonSerializer.Serialize(new
        {
            desks = (desks ?? []).Select(d => new { id = d.Id, x = d.X, y = d.Y }),
            areas = Array.Empty<object>(),
            newDesks = (newDesks ?? []).Select(d => new { areaId = d.AreaId, code = d.Code, x = d.X, y = d.Y, w = d.W, h = d.H, r = d.R }),
            deleteDesks = deleteDesks ?? [],
            deactivateDesks = deactivateDesks ?? [],
        });

    private async Task AddBookingAsync(Guid deskId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = TestData.AddUser(db);
        db.Bookings.Add(Booking.Create(deskId, user.Id, TestData.At(8), TestData.At(12), TestData.Now));
        await db.SaveChangesAsync();
    }

    private async Task<string> AddUserWithRoleAsync(Func<Guid, UserRoleAssignment> grant)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = TestData.AddUser(db);
        db.UserRoleAssignments.Add(grant(user.Id));
        await db.SaveChangesAsync();
        return user.DomainUsername;
    }
}
