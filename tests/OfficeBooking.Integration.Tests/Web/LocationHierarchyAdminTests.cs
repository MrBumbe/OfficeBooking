using System.Net;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Admin: floors, areas &amp; desks (T11) – allowed + forbidden per role/scope, validation, bulk-add, bookable toggle,
/// deactivate, delete only while unreferenced (ADR-011), audit.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class LocationHierarchyAdminTests(PostgresWebApplicationFactory factory)
{
    private const string User = "DOMAIN\\test.user1";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    // ---- navigation / access ---------------------------------------------------------------------------------------

    [Fact]
    public async Task HierarchyPages_SiteAdminOfSite_SeesBreadcrumbsAndChildren()
    {
        var site = await NewSiteAsync(deskCount: 2);
        using var client = new PageClient(factory, site.Admin);

        var building = await client.GetPageAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}");
        var floor = await client.GetPageAsync($"/Admin/Sites/Floors/Details/{site.FloorId}");
        var area = await client.GetPageAsync($"/Admin/Sites/Areas/Details/{site.AreaId}");

        Assert.Contains($"/Admin/Sites/Floors/Details/{site.FloorId}", building, StringComparison.Ordinal);
        Assert.Contains($"/Admin/Sites/Areas/Details/{site.AreaId}", floor, StringComparison.Ordinal);
        Assert.Contains($"/Admin/Sites/Buildings/Details/{site.BuildingId}", area, StringComparison.Ordinal); // breadcrumb
        Assert.Contains($"/Admin/Sites/Details/{site.SiteId}", area, StringComparison.Ordinal);
        Assert.Equal(2, CountOf(area, "data-testid=\"desk-row\""));
    }

    [Fact]
    public async Task HierarchyPages_AreForbiddenForSiteAdminOfAnotherSite_AndForRegularUsers()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var other = await NewSiteAsync(deskCount: 0);
        using var foreignAdmin = new PageClient(factory, other.Admin);
        using var user = new PageClient(factory, User);

        string[] paths =
        [
            $"/Admin/Sites/Buildings/Details/{site.BuildingId}",
            $"/Admin/Sites/Floors/Details/{site.FloorId}",
            $"/Admin/Sites/Floors/Edit/{site.FloorId}",
            $"/Admin/Sites/Areas/Details/{site.AreaId}",
            $"/Admin/Sites/Areas/Edit/{site.AreaId}",
            $"/Admin/Sites/Desks/Edit/{site.DeskIds[0]}",
            $"/Admin/Sites/Buildings/{site.BuildingId}/Floors/Create",
            $"/Admin/Sites/Floors/{site.FloorId}/Areas/Create",
            $"/Admin/Sites/Areas/{site.AreaId}/Desks/Create",
            $"/Admin/Sites/Areas/{site.AreaId}/Desks/Bulk",
        ];
        foreach (var path in paths)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await foreignAdmin.GetAsync(path)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(path)).Status);
        }
    }

    [Fact]
    public async Task HierarchyPages_UnknownIds_AreNotFound()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Admin/Sites/Floors/Details/{Guid.CreateVersion7()}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Admin/Sites/Areas/Details/{Guid.CreateVersion7()}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Admin/Sites/Desks/Edit/{Guid.CreateVersion7()}")).Status);
    }

    [Fact]
    public async Task AreaPage_ShowsNoticeWhenAnAncestorIsInactive()
    {
        var site = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        var floorPage = await client.GetPageAsync($"/Admin/Sites/Floors/Details/{site.FloorId}");
        Assert.DoesNotContain("data-testid=\"inactive-ancestor\"", floorPage, StringComparison.Ordinal);

        var buildingPage = await client.GetPageAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}");
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}?handler=Deactivate", buildingPage)).Status);

        var areaPage = await client.GetPageAsync($"/Admin/Sites/Areas/Details/{site.AreaId}");
        Assert.Contains("data-testid=\"inactive-ancestor\"", areaPage, StringComparison.Ordinal);
    }

    // ---- floors ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateFloor_SiteAdmin_CreatesAuditedFloor_AndRejectsCaseInsensitiveDuplicate()
    {
        var site = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Buildings/{site.BuildingId}/Floors/Create");

        var post = await client.PostAsync($"/Admin/Sites/Buildings/{site.BuildingId}/Floors/Create", form,
            ("Input.Name", " Floor 2 "), ("Input.SortOrder", "20"));
        var duplicate = await client.PostAsync($"/Admin/Sites/Buildings/{site.BuildingId}/Floors/Create", form,
            ("Input.Name", "FLOOR 2"), ("Input.SortOrder", "30"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        var floor = await QueryAsync(db => db.Floors.SingleAsync(f => f.BuildingId == site.BuildingId && f.Name == "Floor 2"));
        Assert.Equal($"/Admin/Sites/Floors/Details/{floor.Id}", post.Location);
        Assert.Equal(HttpStatusCode.OK, duplicate.Status);
        Assert.Contains("Another floor in this building already has this name.", duplicate.Html, StringComparison.Ordinal);

        var audit = Assert.Single(await AuditAsync(floor.Id));
        Assert.Equal(AuditActions.Created, audit.Action);
        Assert.Equal(site.SiteId, audit.SiteId);
        Assert.Equal(site.Admin, audit.Username);
    }

    [Fact]
    public async Task CreateFloor_IsForbiddenInBuildingOfAnotherSite()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var other = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, other.Admin);
        var tokenSource = await client.GetPageAsync($"/Admin/Sites/Buildings/{other.BuildingId}/Floors/Create");

        var post = await client.PostAsync($"/Admin/Sites/Buildings/{site.BuildingId}/Floors/Create", tokenSource,
            ("Input.Name", "Intruder floor"), ("Input.SortOrder", "0"));

        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.False(await QueryAsync(db => db.Floors.AnyAsync(f => f.BuildingId == site.BuildingId && f.Name == "Intruder floor")));
    }

    [Fact]
    public async Task EditFloor_SiteAdmin_Saves_ForeignAdmin_IsForbidden_StaleVersion_Conflicts()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var other = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        using var foreign = new PageClient(factory, other.Admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Floors/Edit/{site.FloorId}");
        var version = PageClient.RowVersionIn(form);

        var post = await client.PostAsync($"/Admin/Sites/Floors/Edit/{site.FloorId}", form,
            ("Input.Name", "Ground floor"), ("Input.SortOrder", "1"), ("RowVersion", version));
        var stale = await client.PostAsync($"/Admin/Sites/Floors/Edit/{site.FloorId}", form,
            ("Input.Name", "Stale name"), ("Input.SortOrder", "1"), ("RowVersion", version));
        var foreignPost = await foreign.PostAsync($"/Admin/Sites/Floors/Edit/{site.FloorId}",
            await foreign.GetPageAsync($"/Admin/Sites/Floors/Edit/{other.FloorId}"),
            ("Input.Name", "Hijacked"), ("Input.SortOrder", "1"), ("RowVersion", version));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal($"/Admin/Sites/Floors/Details/{site.FloorId}", post.Location);
        Assert.Equal(HttpStatusCode.OK, stale.Status);
        Assert.Contains("Someone else changed this item", stale.Html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, foreignPost.Status);
        Assert.Equal("Ground floor", (await QueryAsync(db => db.Floors.SingleAsync(f => f.Id == site.FloorId))).Name);
        Assert.Equal(AuditActions.Modified, (await AuditAsync(site.FloorId)).Last().Action);
    }

    [Fact]
    public async Task DeleteFloor_WithAreas_IsRefused_EmptyFloor_IsDeletedAndAudited()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var emptyFloorId = await AddAsync(db => Floor.Create(site.BuildingId, "Empty " + TestData.UniqueSuffix()));
        using var client = new PageClient(factory, site.Admin);
        var page = await client.GetPageAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}");

        var refused = await client.PostAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}?handler=DeleteChild&childId={site.FloorId}", page);
        var deleted = await client.PostAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}?handler=DeleteChild&childId={emptyFloorId}", page);

        Assert.Equal(HttpStatusCode.Redirect, refused.Status);
        Assert.Equal($"/Admin/Sites/Buildings/Details/{site.BuildingId}", refused.Location);
        Assert.True(await QueryAsync(db => db.Floors.AnyAsync(f => f.Id == site.FloorId)));
        Assert.Equal(HttpStatusCode.Redirect, deleted.Status);
        Assert.False(await QueryAsync(db => db.Floors.AnyAsync(f => f.Id == emptyFloorId)));

        var audit = (await AuditAsync(emptyFloorId)).Last();
        Assert.Equal(AuditActions.Deleted, audit.Action);
        Assert.Equal(site.SiteId, audit.SiteId);
    }

    [Fact]
    public async Task DeactivateAndReactivateFloor_IsAudited_ForeignAdmin_IsForbidden()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var other = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        using var foreign = new PageClient(factory, other.Admin);
        var page = await client.GetPageAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}");
        var foreignPage = await foreign.GetPageAsync($"/Admin/Sites/Buildings/Details/{other.BuildingId}");

        var forbidden = await foreign.PostAsync($"/Admin/Sites/Buildings/Details/{other.BuildingId}?handler=DeactivateChild&childId={site.FloorId}", foreignPage);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.Status);
        Assert.True((await QueryAsync(db => db.Floors.SingleAsync(f => f.Id == site.FloorId))).IsActive);

        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}?handler=DeactivateChild&childId={site.FloorId}", page)).Status);
        Assert.False((await QueryAsync(db => db.Floors.SingleAsync(f => f.Id == site.FloorId))).IsActive);
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}?handler=ReactivateChild&childId={site.FloorId}", page)).Status);

        var actions = (await AuditAsync(site.FloorId)).Select(a => a.Action).ToList();
        Assert.Equal([AuditActions.Created, AuditActions.Deactivated, AuditActions.Reactivated], actions);
    }

    // ---- areas ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateAndEditArea_SiteAdmin_IsAudited_DuplicateOnSameFloor_IsRejected()
    {
        var site = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Floors/{site.FloorId}/Areas/Create");

        var post = await client.PostAsync($"/Admin/Sites/Floors/{site.FloorId}/Areas/Create", form,
            ("Input.Name", "Quiet zone"), ("Input.SortOrder", "10"));
        var duplicate = await client.PostAsync($"/Admin/Sites/Floors/{site.FloorId}/Areas/Create", form,
            ("Input.Name", "quiet ZONE"), ("Input.SortOrder", "10"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Contains("Another area on this floor already has this name.", duplicate.Html, StringComparison.Ordinal);
        var area = await QueryAsync(db => db.Areas.SingleAsync(a => a.FloorId == site.FloorId && a.Name == "Quiet zone"));

        var edit = await client.GetPageAsync($"/Admin/Sites/Areas/Edit/{area.Id}");
        var saved = await client.PostAsync($"/Admin/Sites/Areas/Edit/{area.Id}", edit,
            ("Input.Name", "Focus zone"), ("Input.SortOrder", "5"), ("RowVersion", PageClient.RowVersionIn(edit)));

        Assert.Equal(HttpStatusCode.Redirect, saved.Status);
        Assert.Equal($"/Admin/Sites/Areas/Details/{area.Id}", saved.Location);
        var actions = (await AuditAsync(area.Id)).Select(a => a.Action).ToList();
        Assert.Equal([AuditActions.Created, AuditActions.Modified], actions);
        Assert.All(await AuditAsync(area.Id), a => Assert.Equal(site.SiteId, a.SiteId));
    }

    [Fact]
    public async Task DeleteArea_WithDesks_IsRefused_EmptyArea_IsDeleted()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var emptyAreaId = await AddAsync(db => Area.Create(site.FloorId, "Empty " + TestData.UniqueSuffix()));
        using var client = new PageClient(factory, site.Admin);
        var page = await client.GetPageAsync($"/Admin/Sites/Floors/Details/{site.FloorId}");

        await client.PostAsync($"/Admin/Sites/Floors/Details/{site.FloorId}?handler=DeleteChild&childId={site.AreaId}", page);
        var deleted = await client.PostAsync($"/Admin/Sites/Floors/Details/{site.FloorId}?handler=DeleteChild&childId={emptyAreaId}", page);

        Assert.True(await QueryAsync(db => db.Areas.AnyAsync(a => a.Id == site.AreaId)));
        Assert.Equal(HttpStatusCode.Redirect, deleted.Status);
        Assert.False(await QueryAsync(db => db.Areas.AnyAsync(a => a.Id == emptyAreaId)));
        Assert.Equal(AuditActions.Deleted, (await AuditAsync(emptyAreaId)).Last().Action);
    }

    // ---- desks ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateDesk_NormalizesCode_RejectsDuplicateAnywhereOnSite_AndAudits()
    {
        var site = await NewSiteAsync(deskCount: 1); // has desk D01
        using var client = new PageClient(factory, site.Admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Create");

        var post = await client.PostAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Create", form,
            ("Input.Code", " w12 "), ("Input.Name", "Window seat"), ("Input.IsBookable", "true"));
        var duplicate = await client.PostAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Create", form,
            ("Input.Code", "d01"), ("Input.IsBookable", "true"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal($"/Admin/Sites/Areas/Details/{site.AreaId}", post.Location);
        Assert.Equal(HttpStatusCode.OK, duplicate.Status);
        Assert.Contains("Another desk on this site already uses this code.", duplicate.Html, StringComparison.Ordinal);

        var desk = await QueryAsync(db => db.Desks.SingleAsync(d => d.SiteId == site.SiteId && d.Code == "W12"));
        Assert.Equal("Window seat", desk.Name);
        Assert.Equal(site.AreaId, desk.AreaId);
        var audit = Assert.Single(await AuditAsync(desk.Id));
        Assert.Equal(AuditActions.Created, audit.Action);
        Assert.Equal(site.SiteId, audit.SiteId);
    }

    [Fact]
    public async Task CreateDesk_SameCodeOnAnotherSite_IsAllowed_ForeignArea_IsForbidden()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var other = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, other.Admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Areas/{other.AreaId}/Desks/Create");

        var own = await client.PostAsync($"/Admin/Sites/Areas/{other.AreaId}/Desks/Create", form,
            ("Input.Code", "D01"), ("Input.IsBookable", "true"));
        var foreign = await client.PostAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Create", form,
            ("Input.Code", "X99"), ("Input.IsBookable", "true"));

        Assert.Equal(HttpStatusCode.Redirect, own.Status);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.Status);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.SiteId == site.SiteId && d.Code == "X99")));
    }

    [Fact]
    public async Task BulkAddDesks_CreatesRange_AllOrNothingOnDuplicates_AndRejectsBadRanges()
    {
        var site = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, site.Admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Bulk");

        var post = await client.PostAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Bulk", form,
            ("Input.Range", "a01-a05"), ("Input.IsBookable", "false"));
        var overlapping = await client.PostAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Bulk", form,
            ("Input.Range", "A04-A08"), ("Input.IsBookable", "true"));
        var invalid = await client.PostAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Bulk", form,
            ("Input.Range", "A10-A01"), ("Input.IsBookable", "true"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        var desks = await QueryAsync(db => db.Desks.Where(d => d.AreaId == site.AreaId).OrderBy(d => d.Code).ToListAsync());
        Assert.Equal(["A01", "A02", "A03", "A04", "A05"], desks.Select(d => d.Code));
        Assert.All(desks, d => Assert.False(d.IsBookable));

        Assert.Equal(HttpStatusCode.OK, overlapping.Status);
        Assert.Contains("already used on this site: A04, A05", overlapping.Html, StringComparison.Ordinal);
        Assert.Contains("must not be lower", invalid.Html, StringComparison.Ordinal);
        Assert.Equal(5, await QueryAsync(db => db.Desks.CountAsync(d => d.AreaId == site.AreaId)));

        // One audit row per created desk.
        foreach (var desk in desks)
        {
            Assert.Equal(AuditActions.Created, Assert.Single(await AuditAsync(desk.Id)).Action);
        }
    }

    [Fact]
    public async Task BulkAddDesks_IsForbiddenInAreaOfAnotherSite()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var other = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, other.Admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Areas/{other.AreaId}/Desks/Bulk");

        var post = await client.PostAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Bulk", form,
            ("Input.Range", "Z01-Z03"), ("Input.IsBookable", "true"));

        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.Equal(0, await QueryAsync(db => db.Desks.CountAsync(d => d.AreaId == site.AreaId)));
    }

    [Fact]
    public async Task EditDesk_MovesWithinSite_ButNotToAnotherSitesArea()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var other = await NewSiteAsync(deskCount: 0);
        var secondAreaId = await AddAsync(db => Area.Create(site.FloorId, "Second " + TestData.UniqueSuffix()));
        var deskId = site.DeskIds[0];
        using var client = new PageClient(factory, site.Admin);

        var form = await client.GetPageAsync($"/Admin/Sites/Desks/Edit/{deskId}");
        Assert.Contains(secondAreaId.ToString(), form, StringComparison.Ordinal);       // area picker offers own site's areas
        Assert.DoesNotContain(other.AreaId.ToString(), form, StringComparison.Ordinal);

        var foreignMove = await client.PostAsync($"/Admin/Sites/Desks/Edit/{deskId}", form,
            ("Input.Code", "D01"), ("Input.AreaId", other.AreaId.ToString()), ("Input.IsBookable", "true"),
            ("RowVersion", PageClient.RowVersionIn(form)));
        var move = await client.PostAsync($"/Admin/Sites/Desks/Edit/{deskId}", form,
            ("Input.Code", "D01"), ("Input.Name", "Moved"), ("Input.AreaId", secondAreaId.ToString()), ("Input.IsBookable", "true"),
            ("RowVersion", PageClient.RowVersionIn(form)));

        Assert.Equal(HttpStatusCode.OK, foreignMove.Status);
        Assert.Contains("Select an area on this desk&#x27;s site.", foreignMove.Html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, move.Status);
        Assert.Equal($"/Admin/Sites/Areas/Details/{secondAreaId}", move.Location);
        var desk = await QueryAsync(db => db.Desks.SingleAsync(d => d.Id == deskId));
        Assert.Equal(secondAreaId, desk.AreaId);
        Assert.Equal(site.SiteId, desk.SiteId);
        var audit = (await AuditAsync(deskId)).Last();
        Assert.Equal(AuditActions.Modified, audit.Action);
        Assert.Contains(secondAreaId.ToString(), audit.NewValues, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EditDesk_IsForbiddenForSiteAdminOfAnotherSite()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var other = await NewSiteAsync(deskCount: 1);
        using var client = new PageClient(factory, other.Admin);
        var tokenSource = await client.GetPageAsync($"/Admin/Sites/Desks/Edit/{other.DeskIds[0]}");

        var post = await client.PostAsync($"/Admin/Sites/Desks/Edit/{site.DeskIds[0]}", tokenSource,
            ("Input.Code", "HIJACK"), ("Input.AreaId", site.AreaId.ToString()), ("Input.IsBookable", "true"),
            ("RowVersion", PageClient.RowVersionIn(tokenSource)));

        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.Equal("D01", (await QueryAsync(db => db.Desks.SingleAsync(d => d.Id == site.DeskIds[0]))).Code);
    }

    [Fact]
    public async Task BookableToggle_IsAudited_AndForbiddenForForeignAdmin()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var other = await NewSiteAsync(deskCount: 0);
        var deskId = site.DeskIds[0];
        using var client = new PageClient(factory, site.Admin);
        using var foreign = new PageClient(factory, other.Admin);
        var page = await client.GetPageAsync($"/Admin/Sites/Areas/Details/{site.AreaId}");
        var foreignPage = await foreign.GetPageAsync($"/Admin/Sites/Areas/Details/{other.AreaId}");

        var forbidden = await foreign.PostAsync($"/Admin/Sites/Areas/Details/{other.AreaId}?handler=SetBookable&childId={deskId}&bookable=false", foreignPage);
        var blocked = await client.PostAsync($"/Admin/Sites/Areas/Details/{site.AreaId}?handler=SetBookable&childId={deskId}&bookable=false", page);

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.Status);
        Assert.Equal(HttpStatusCode.Redirect, blocked.Status);
        Assert.Equal($"/Admin/Sites/Areas/Details/{site.AreaId}", blocked.Location);
        var desk = await QueryAsync(db => db.Desks.SingleAsync(d => d.Id == deskId));
        Assert.False(desk.IsBookable);
        Assert.True(desk.IsActive);
        Assert.Contains("data-testid=\"desk-blocked\"", await client.GetPageAsync($"/Admin/Sites/Areas/Details/{site.AreaId}"), StringComparison.Ordinal);
        var audit = (await AuditAsync(deskId)).Last();
        Assert.Equal(AuditActions.Modified, audit.Action);
        using var json = System.Text.Json.JsonDocument.Parse(audit.NewValues!);
        Assert.False(json.RootElement.GetProperty(nameof(Desk.IsBookable)).GetBoolean());
    }

    [Fact]
    public async Task DeactivateDesk_IsAudited()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var deskId = site.DeskIds[0];
        using var client = new PageClient(factory, site.Admin);
        var page = await client.GetPageAsync($"/Admin/Sites/Areas/Details/{site.AreaId}");

        var post = await client.PostAsync($"/Admin/Sites/Areas/Details/{site.AreaId}?handler=DeactivateChild&childId={deskId}", page);

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.False((await QueryAsync(db => db.Desks.SingleAsync(d => d.Id == deskId))).IsActive);
        Assert.Equal(AuditActions.Deactivated, (await AuditAsync(deskId)).Last().Action);
    }

    [Fact]
    public async Task DeleteDesk_NeverBooked_IsDeleted_BookedDesk_IsKept()
    {
        var site = await NewSiteAsync(deskCount: 2);
        var (bookedId, freeId) = (site.DeskIds[0], site.DeskIds[1]);
        await AddBookingAsync(bookedId, cancel: true); // even a cancelled booking keeps the desk
        using var client = new PageClient(factory, site.Admin);
        var page = await client.GetPageAsync($"/Admin/Sites/Areas/Details/{site.AreaId}");
        Assert.Equal(1, CountOf(page, "aria-label=\"Delete "));          // only the never-booked desk offers delete

        var refused = await client.PostAsync($"/Admin/Sites/Areas/Details/{site.AreaId}?handler=DeleteChild&childId={bookedId}", page);
        var deleted = await client.PostAsync($"/Admin/Sites/Areas/Details/{site.AreaId}?handler=DeleteChild&childId={freeId}", page);

        Assert.Equal(HttpStatusCode.Redirect, refused.Status);
        Assert.True(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == bookedId)));
        Assert.Equal(HttpStatusCode.Redirect, deleted.Status);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == freeId)));
        var audit = (await AuditAsync(freeId)).Last();
        Assert.Equal(AuditActions.Deleted, audit.Action);
        Assert.Equal(site.SiteId, audit.SiteId);
        Assert.Equal(site.Admin, audit.Username);
    }

    [Fact]
    public async Task DeleteDesk_IsForbiddenForSiteAdminOfAnotherSite()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var other = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, other.Admin);
        var page = await client.GetPageAsync($"/Admin/Sites/Areas/Details/{other.AreaId}");

        var post = await client.PostAsync($"/Admin/Sites/Areas/Details/{other.AreaId}?handler=DeleteChild&childId={site.DeskIds[0]}", page);

        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.True(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == site.DeskIds[0])));
    }

    [Fact]
    public async Task GlobalAdmin_ManagesDesksOnAnySite()
    {
        var site = await NewSiteAsync(deskCount: 0);
        using var client = new PageClient(factory, GlobalAdmin);
        var form = await client.GetPageAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Bulk");

        var post = await client.PostAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Bulk", form,
            ("Input.Range", "G1-G3"), ("Input.IsBookable", "true"));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal(3, await QueryAsync(db => db.Desks.CountAsync(d => d.AreaId == site.AreaId && d.IsBookable)));
    }

    // ---- buildings (delete, added in T11) ---------------------------------------------------------------------------

    [Fact]
    public async Task DeleteBuilding_WithFloors_IsRefused_EmptyBuilding_IsDeleted()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var emptyId = await AddAsync(db => Building.Create(site.SiteId, "Empty " + TestData.UniqueSuffix()));
        using var client = new PageClient(factory, site.Admin);
        var page = await client.GetPageAsync($"/Admin/Sites/Details/{site.SiteId}");

        var refused = await client.PostAsync($"/Admin/Sites/Details/{site.SiteId}?handler=DeleteBuilding&buildingId={site.BuildingId}", page);
        var deleted = await client.PostAsync($"/Admin/Sites/Details/{site.SiteId}?handler=DeleteBuilding&buildingId={emptyId}", page);

        Assert.Equal(HttpStatusCode.Redirect, refused.Status);
        Assert.True(await QueryAsync(db => db.Buildings.AnyAsync(b => b.Id == site.BuildingId)));
        Assert.Equal(HttpStatusCode.Redirect, deleted.Status);
        Assert.False(await QueryAsync(db => db.Buildings.AnyAsync(b => b.Id == emptyId)));
        Assert.Equal(AuditActions.Deleted, (await AuditAsync(emptyId)).Last().Action);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record TestSite(Guid SiteId, Guid BuildingId, Guid FloorId, Guid AreaId, IReadOnlyList<Guid> DeskIds, string Admin);

    /// <summary>A fresh site (building/floor/area + desks D01…) and a new user who is Site Admin of only that site.</summary>
    private async Task<TestSite> NewSiteAsync(int deskCount)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, area, desks) = TestData.AddSiteWithDesks(db, deskCount);
        var user = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteAdmin(user.Id, site.Id));
        await db.SaveChangesAsync();

        var floor = await db.Floors.AsNoTracking().SingleAsync(f => f.Id == area.FloorId);
        return new TestSite(site.Id, floor.BuildingId, floor.Id, area.Id, [.. desks.Select(d => d.Id)], user.DomainUsername);
    }

    private async Task<Guid> AddAsync<T>(Func<Infrastructure.Persistence.AppDbContext, T> create)
        where T : Domain.Common.Entity
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var entity = create(db);
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity.Id;
    }

    private async Task AddBookingAsync(Guid deskId, bool cancel)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = TestData.AddUser(db);
        var booking = Booking.Create(deskId, user.Id, TestData.At(8), TestData.At(12), TestData.Now);
        if (cancel)
        {
            booking.Cancel(user.Id, TestData.Now);
        }

        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
    }

    private async Task<T> QueryAsync<T>(Func<Infrastructure.Persistence.AppDbContext, Task<T>> query)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await query(db);
    }

    private async Task<List<AuditEntry>> AuditAsync(Guid entityId)
    {
        var id = entityId.ToString();
        return await QueryAsync(db => db.AuditEntries.AsNoTracking().Where(e => e.EntityId == id).OrderBy(e => e.Id).ToListAsync());
    }

    private static int CountOf(string html, string token) =>
        (html.Length - html.Replace(token, string.Empty, StringComparison.Ordinal).Length) / token.Length;
}
