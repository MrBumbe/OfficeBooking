using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Floor plans (T17b): upload (allowed + forbidden, content checks), layout save (validation, conflict, audit), the image
/// endpoint (visibility, headers), the plan in the booking/occupancy views, and clean-up when desks/areas/floors go.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public partial class FloorPlanTests(PostgresWebApplicationFactory factory)
{
    private const string User = "DOMAIN\\test.user1";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    private static readonly BookingPolicySettings Open = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 30, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: true, CancellationCutoff: null);

    private static readonly string DayText = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm")).DateTime)
        .AddDays(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ---- access ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Editor_SiteAdminOfTheSite_SeesUploadForm_FloorPageLinksToIt()
    {
        var site = await NewSiteAsync();
        using var client = new PageClient(factory, site.Admin);

        var floorPage = await client.GetPageAsync($"/Admin/Sites/Floors/Details/{site.FloorId}");
        var editor = await client.GetPageAsync(PlanPath(site));

        Assert.Contains($"href=\"{PlanPath(site)}\"", floorPage, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"plan-empty\"", editor, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"plan-upload-form\"", editor, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"plan-editor\"", editor, StringComparison.Ordinal); // no image yet
    }

    [Fact]
    public async Task Editor_And_Upload_AreForbiddenForOtherSitesAdmin_AndRegularUsers()
    {
        var site = await NewSiteAsync();
        var other = await NewSiteAsync();
        using var foreignAdmin = new PageClient(factory, other.Admin);
        using var user = new PageClient(factory, User);
        var tokenPage = await foreignAdmin.GetPageAsync(PlanPath(other));

        Assert.Equal(HttpStatusCode.Forbidden, (await foreignAdmin.GetAsync(PlanPath(site))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(PlanPath(site))).Status);

        var upload = await foreignAdmin.PostFileAsync($"{PlanPath(site)}?handler=Upload", tokenPage, "file", "plan.png", TestImages.Png(200, 100), "image/png");
        var layout = await foreignAdmin.PostAsync($"{PlanPath(site)}?handler=SaveLayout", tokenPage, ("layout", "{\"desks\":[],\"areas\":[]}"), ("rowVersion", "1"));
        var delete = await foreignAdmin.PostAsync($"{PlanPath(site)}?handler=Delete", tokenPage);

        Assert.Equal(HttpStatusCode.Forbidden, upload.Status);
        Assert.Equal(HttpStatusCode.Forbidden, layout.Status);
        Assert.Equal(HttpStatusCode.Forbidden, delete.Status);
        Assert.False(await QueryAsync(db => db.FloorPlans.AnyAsync(p => p.FloorId == site.FloorId)));
    }

    [Fact]
    public async Task Editor_UnknownFloor_IsNotFound()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Admin/Sites/Floors/Plan/{Guid.CreateVersion7()}")).Status);
    }

    // ---- upload ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Upload_StoresDetectedTypeAndSize_Audited_ReplaceKeepsTheLayout()
    {
        var site = await NewSiteAsync();
        using var client = new PageClient(factory, site.Admin);

        await UploadAsync(client, site, TestImages.Png(400, 300));
        var plan = await QueryAsync(db => db.FloorPlans.AsNoTracking().SingleAsync(p => p.FloorId == site.FloorId));
        Assert.Equal((FloorPlanImageInfo.Png, 400, 300), (plan.ImageContentType, plan.ImageWidth, plan.ImageHeight));
        Assert.Equal("plan.png", plan.FileName);
        var audit = Assert.Single(await AuditAsync(plan.Id));
        Assert.Equal(AuditActions.Created, audit.Action);
        Assert.Equal(site.SiteId, audit.SiteId);
        Assert.DoesNotContain("Data", audit.NewValues ?? string.Empty, StringComparison.Ordinal); // no image bytes in the audit trail

        await SaveLayoutAsync(client, site, Layout(desks: [(site.DeskIds[0], 0.25, 0.5)]));
        await UploadAsync(client, site, TestImages.Png(800, 600, 200, 0, 0));

        var replaced = await QueryAsync(db => db.FloorPlans.AsNoTracking().SingleAsync(p => p.FloorId == site.FloorId));
        Assert.Equal(plan.Id, replaced.Id);
        Assert.Equal((800, 600), (replaced.ImageWidth, replaced.ImageHeight));
        Assert.NotEqual(plan.ImageSha256, replaced.ImageSha256);
        Assert.Equal(1, await QueryAsync(db => db.FloorPlanDesks.CountAsync(p => p.FloorPlanId == plan.Id)));
    }

    [Theory]
    [InlineData("plan.svg", "image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")]
    [InlineData("plan.png", "image/png", "<html><body>not an image</body></html>")]
    [InlineData("plan.gif", "image/gif", "GIF89a..........")]
    public async Task Upload_NonImageOrUnsupportedType_IsRejected(string fileName, string contentType, string content)
    {
        var site = await NewSiteAsync();
        using var client = new PageClient(factory, site.Admin);
        var page = await client.GetPageAsync(PlanPath(site));

        var post = await client.PostFileAsync($"{PlanPath(site)}?handler=Upload", page, "file", fileName, System.Text.Encoding.UTF8.GetBytes(content), contentType);
        var after = await client.GetPageAsync(PlanPath(site));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Contains("The file is not a PNG, JPEG or WebP image.", after, StringComparison.Ordinal);
        Assert.False(await QueryAsync(db => db.FloorPlans.AnyAsync(p => p.FloorId == site.FloorId)));
    }

    // ---- layout ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SaveLayout_PlacesDesksAndAreas_Audited_AndRemovesWhatIsLeftOut()
    {
        var site = await NewSiteAsync(deskCount: 3);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        await SaveLayoutAsync(client, site, Layout(
            desks: [(site.DeskIds[0], 0.1, 0.2), (site.DeskIds[1], 0.3, 0.4)],
            areas: [(site.AreaId, 0.05, 0.05, 0.5, 0.5)]));
        await SaveLayoutAsync(client, site, Layout(desks: [(site.DeskIds[1], 0.6, 0.7)]));

        var placements = await QueryAsync(db => db.FloorPlanDesks.AsNoTracking().ToListAsync());
        var mine = placements.Where(p => site.DeskIds.Contains(p.DeskId)).ToList();
        var placed = Assert.Single(mine);
        Assert.Equal((site.DeskIds[1], 0.6, 0.7), (placed.DeskId, placed.X, placed.Y));
        Assert.False(await QueryAsync(db => db.FloorPlanAreas.AnyAsync(s => s.AreaId == site.AreaId)));

        var plan = await QueryAsync(db => db.FloorPlans.AsNoTracking().SingleAsync(p => p.FloorId == site.FloorId));
        Assert.Equal(2, plan.LayoutVersion);
        var deskAudit = await QueryAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(FloorPlanDesk) && a.SiteId == site.SiteId).Select(a => a.Action).ToListAsync());
        Assert.Equal(2, deskAudit.Count(a => a == AuditActions.Created));
        Assert.Equal(1, deskAudit.Count(a => a == AuditActions.Deleted));
        Assert.Contains(AuditActions.Modified, deskAudit); // the second desk was moved
        Assert.Contains(await QueryAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(FloorPlanArea) && a.SiteId == site.SiteId).Select(a => a.Action).ToListAsync()), a => a == AuditActions.Deleted);
    }

    [Fact]
    public async Task SaveLayout_DeskOfAnotherFloor_OrPositionOutsideThePlan_IsRejected()
    {
        var site = await NewSiteAsync();
        var other = await NewSiteAsync();
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var foreign = await SaveLayoutAsync(client, site, Layout(desks: [(other.DeskIds[0], 0.5, 0.5)]));
        var outside = await SaveLayoutAsync(client, site, Layout(desks: [(site.DeskIds[0], 1.5, 0.5)]));
        var broken = await SaveLayoutAsync(client, site, "{not json");

        Assert.Contains("not on this floor", foreign, StringComparison.Ordinal);
        Assert.Contains("must be between 0 and 1", outside, StringComparison.Ordinal);
        Assert.Contains("The layout could not be read.", broken, StringComparison.Ordinal);
        Assert.False(await QueryAsync(db => db.FloorPlanDesks.AnyAsync(p => p.DeskId == site.DeskIds[0] || p.DeskId == other.DeskIds[0])));
    }

    // ---- desk shapes (T17g) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task SaveLayout_DeskShapes_AreStoredNormalisedAndAudited_ResetToDotClearsThem()
    {
        var site = await NewSiteAsync(deskCount: 2);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var page = await SaveLayoutAsync(client, site, ShapeLayout(
            (site.DeskIds[0], 0.3, 0.4, 0.06, 0.03, -90.0),
            (site.DeskIds[1], 0.6, 0.4, null, null, null)));

        Assert.Contains("Layout saved: 2 desks", page, StringComparison.Ordinal);
        var shaped = await QueryAsync(db => db.FloorPlanDesks.AsNoTracking().SingleAsync(p => p.DeskId == site.DeskIds[0]));
        var dot = await QueryAsync(db => db.FloorPlanDesks.AsNoTracking().SingleAsync(p => p.DeskId == site.DeskIds[1]));
        Assert.Equal((0.06, 0.03, 270d), (shaped.Width!.Value, shaped.Height!.Value, shaped.Rotation));
        Assert.False(dot.HasShape);
        var created = (await AuditAsync(shaped.Id)).Single();
        Assert.Contains("\"Width\": 0.06", created.NewValues, StringComparison.Ordinal);
        Assert.Contains("\"Rotation\": 270", created.NewValues, StringComparison.Ordinal);

        // The editor gets the shape back (w/h/r) to continue editing.
        Assert.Contains("\"w\":0.06,\"h\":0.03,\"r\":270", page, StringComparison.Ordinal);

        // Reset to dot: the editor posts the desk without w/h.
        await SaveLayoutAsync(client, site, ShapeLayout((site.DeskIds[0], 0.3, 0.4, null, null, null)));

        var reset = await QueryAsync(db => db.FloorPlanDesks.AsNoTracking().SingleAsync(p => p.DeskId == site.DeskIds[0]));
        Assert.Equal((null, null, 0d), (reset.Width, reset.Height, reset.Rotation));
        var modified = (await AuditAsync(shaped.Id)).Last();
        Assert.Equal(AuditActions.Modified, modified.Action);
        Assert.Contains("\"Width\": null", modified.NewValues, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.06, null, "needs both a width and a height")]
    [InlineData(0.6, 0.03, "between 0.2 % and 50 % of the plan width")]
    [InlineData(0.0005, 0.03, "between 0.2 % and 50 % of the plan width")]
    public async Task SaveLayout_InvalidDeskShape_IsRejected_NothingStored(double? width, double? height, string message)
    {
        var site = await NewSiteAsync(deskCount: 1);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));

        var page = await SaveLayoutAsync(client, site, ShapeLayout((site.DeskIds[0], 0.5, 0.5, width, height, 10.0)));

        Assert.Contains(message, page, StringComparison.Ordinal);
        Assert.False(await QueryAsync(db => db.FloorPlanDesks.AnyAsync(p => p.DeskId == site.DeskIds[0])));
    }

    [Fact]
    public async Task SaveLayout_WithShapes_IsForbiddenForOtherSitesAdmin()
    {
        var site = await NewSiteAsync(deskCount: 1);
        var other = await NewSiteAsync();
        using var admin = new PageClient(factory, site.Admin);
        await UploadAsync(admin, site, TestImages.Png(400, 300));
        using var foreignAdmin = new PageClient(factory, other.Admin);
        var tokenPage = await foreignAdmin.GetPageAsync(PlanPath(other));
        var rowVersion = RowVersionOf(await admin.GetPageAsync(PlanPath(site)));

        var post = await foreignAdmin.PostAsync($"{PlanPath(site)}?handler=SaveLayout", tokenPage,
            ("layout", ShapeLayout((site.DeskIds[0], 0.5, 0.5, 0.05, 0.02, 0.0))), ("rowVersion", rowVersion));

        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.False(await QueryAsync(db => db.FloorPlanDesks.AnyAsync(p => p.DeskId == site.DeskIds[0])));
    }

    [Theory]
    [InlineData(PlanDeskFill.Translucent, false)]
    [InlineData(PlanDeskFill.Solid, true)]
    public async Task PlanViews_RenderDeskShapes_RotatedByTheirCentre_WithTheSitesFill(PlanDeskFill fill, bool labels)
    {
        var site = await NewSiteAsync(deskCount: 2);
        using var admin = new PageClient(factory, site.Admin);
        await UploadAsync(admin, site, TestImages.Png(400, 300));
        await SaveLayoutAsync(admin, site, ShapeLayout(
            (site.DeskIds[0], 0.25, 0.5, 0.08, 0.04, 90.0),
            (site.DeskIds[1], 0.75, 0.5, null, null, null)));
        await QueryAsync(async db =>
        {
            var entity = await db.Sites.SingleAsync(s => s.Id == site.SiteId);
            entity.SetPlanDeskFill(fill);
            entity.SetShowDeskLabelsOnPlan(labels);
            return await db.SaveChangesAsync();
        });
        using var user = new PageClient(factory, User);

        var booking = await user.GetPageAsync($"/?floor={site.FloorId}&date={DayText}&slot=FullDay");
        var occupancy = await user.GetPageAsync($"/Occupancy?site={site.SiteId}&floor={site.FloorId}&date={DayText}");
        var editor = await admin.GetPageAsync(PlanPath(site));

        foreach (var html in new[] { booking, occupancy })
        {
            Assert.Equal(2, MarkerCodes(html).Count);
            Assert.Contains("data-ob-style=\"left: 25%; top: 50%; width: 8%; aspect-ratio: 0.08 / 0.04; --ob-desk-rot: 90deg;\"", html, StringComparison.Ordinal);
            Assert.Contains("data-ob-style=\"left: 75%; top: 50%;\"", html, StringComparison.Ordinal); // no size = dot marker
            Assert.Matches("class=\"ob-plan-desk ob-plan-desk-free is-shape[^\"]*\"", html);
            Assert.Equal(fill == PlanDeskFill.Solid, html.Contains("class=\"ob-plan is-fill-solid\"", StringComparison.Ordinal));
            Assert.Equal(labels, html.Contains("<span class=\"ob-plan-desk-code\">D01</span>", StringComparison.Ordinal));
            Assert.Contains("D01: Free", html, StringComparison.Ordinal); // status in title / accessible name, not colour only
        }

        Assert.Contains($"data-ob-book=\"{site.DeskIds[0]}\"", booking, StringComparison.Ordinal); // a shape books like a dot
        Assert.Equal(fill == PlanDeskFill.Solid, editor.Contains("class=\"ob-plan is-fill-solid\"", StringComparison.Ordinal));
        Assert.Contains("data-testid=\"plan-shape-panel\"", editor, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveLayout_StaleRowVersion_IsAConflict()
    {
        var site = await NewSiteAsync();
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));
        var stalePage = await client.GetPageAsync(PlanPath(site));

        await SaveLayoutAsync(client, site, Layout(desks: [(site.DeskIds[0], 0.1, 0.1)]));
        var post = await client.PostAsync($"{PlanPath(site)}?handler=SaveLayout", stalePage,
            ("layout", Layout(desks: [(site.DeskIds[0], 0.9, 0.9)])), ("rowVersion", RowVersionOf(stalePage)));
        var after = await client.GetPageAsync(PlanPath(site));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Contains("Someone else changed this item", after, StringComparison.Ordinal);
        var placement = await QueryAsync(db => db.FloorPlanDesks.AsNoTracking().SingleAsync(p => p.DeskId == site.DeskIds[0]));
        Assert.Equal(0.1, placement.X);
    }

    // ---- image endpoint -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Image_IsServedToSignedInUsers_WithSafeHeaders_HiddenWhileTheFloorIsInactive()
    {
        var site = await NewSiteAsync();
        using var admin = new PageClient(factory, site.Admin);
        var png = TestImages.Png(120, 80);
        await UploadAsync(admin, site, png);
        var plan = await QueryAsync(db => db.FloorPlans.AsNoTracking().SingleAsync(p => p.FloorId == site.FloorId));
        var url = $"/floor-plans/{plan.Id}/image?v={plan.ImageSha256[..16]}";
        using var user = new PageClient(factory, User);

        var (status, body, response) = await user.GetRawAsync(url);
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal(png, body);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", string.Join(",", response.Headers.GetValues("X-Content-Type-Options")));
            // The endpoint's sandbox CSP wins over the app-wide policy (T22).
            Assert.Equal("default-src 'none'; sandbox", string.Join(",", response.Headers.GetValues("Content-Security-Policy")));
            Assert.Contains("immutable", response.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await user.GetRawAsync($"/floor-plans/{Guid.CreateVersion7()}/image")).Status);

        var floorPage = await admin.GetPageAsync($"/Admin/Sites/Floors/Details/{site.FloorId}");
        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostAsync($"/Admin/Sites/Floors/Details/{site.FloorId}?handler=Deactivate", floorPage)).Status);

        var (hidden, _, hiddenResponse) = await user.GetRawAsync(url);
        var (managed, _, managedResponse) = await admin.GetRawAsync(url);
        hiddenResponse.Dispose();
        managedResponse.Dispose();
        Assert.Equal(HttpStatusCode.NotFound, hidden);
        Assert.Equal(HttpStatusCode.OK, managed); // the editor still shows it
    }

    // ---- booking & occupancy views ----------------------------------------------------------------------------------

    [Fact]
    public async Task BookingPage_HighlightsTheDeskFromAFindColleagueLink_OnPlanAndGrid()
    {
        var site = await NewSiteAsync(deskCount: 2);
        using var admin = new PageClient(factory, site.Admin);
        await UploadAsync(admin, site, TestImages.Png(400, 300));
        await SaveLayoutAsync(admin, site, Layout(desks: [(site.DeskIds[0], 0.25, 0.5), (site.DeskIds[1], 0.75, 0.5)], areas: []));
        using var user = new PageClient(factory, User);
        var page = $"/?floor={site.FloorId}&date={DayText}&slot=FullDay";

        var html = await user.GetPageAsync($"{page}&highlight={site.DeskIds[1]}");

        Assert.Equal(2, html.Split("is-highlighted").Length - 1); // plan marker + grid tile
        Assert.Equal(2, html.Split("data-ob-highlight=\"true\"").Length - 1);
        Assert.Contains("aria-label=\"Book desk D02 (highlighted)\"", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"highlight-info\"", html, StringComparison.Ordinal);
        Assert.Contains($"highlight={site.DeskIds[1]}", html, StringComparison.Ordinal); // kept in the confirm links

        // A desk that is not on the shown floor highlights nothing.
        var other = await user.GetPageAsync($"{page}&highlight={Guid.CreateVersion7()}");
        Assert.DoesNotContain("is-highlighted", other, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"highlight-info\"", other, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BookingPage_ShowsPlacedDesksOnThePlan_FreeDeskOpensTheBookingDialog()
    {
        var site = await NewSiteAsync(deskCount: 3);
        using var admin = new PageClient(factory, site.Admin);
        await UploadAsync(admin, site, TestImages.Png(400, 300));
        await SaveLayoutAsync(admin, site, Layout(
            desks: [(site.DeskIds[0], 0.25, 0.5), (site.DeskIds[1], 0.75, 0.5)],
            areas: [(site.AreaId, 0.1, 0.1, 0.8, 0.8)]));
        using var user = new PageClient(factory, User);

        var html = await user.GetPageAsync($"/?floor={site.FloorId}&date={DayText}&slot=FullDay");

        Assert.Contains("data-testid=\"floor-plan\"", html, StringComparison.Ordinal);
        Assert.Equal(2, MarkerCodes(html).Count);
        Assert.Contains($"data-ob-book=\"{site.DeskIds[0]}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-ob-style=\"left: 25%; top: 50%;\"", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"plan-area\"", html, StringComparison.Ordinal);
        Assert.Contains("1 desk is not on the plan yet", html, StringComparison.Ordinal);
        Assert.Contains("/js/floor-plan", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlanMarkers_ShowTheDeskCodeAsText_OnlyWhenTheSiteSettingIsOn(bool showLabels)
    {
        var site = await NewSiteAsync(deskCount: 1);
        using var admin = new PageClient(factory, site.Admin);
        await UploadAsync(admin, site, TestImages.Png(400, 300));
        await SaveLayoutAsync(admin, site, Layout(desks: [(site.DeskIds[0], 0.5, 0.5)]));
        await QueryAsync(async db =>
        {
            var entity = await db.Sites.SingleAsync(s => s.Id == site.SiteId);
            entity.SetShowDeskLabelsOnPlan(showLabels);
            return await db.SaveChangesAsync();
        });
        using var user = new PageClient(factory, User);

        var booking = await user.GetPageAsync($"/?floor={site.FloorId}&date={DayText}&slot=FullDay");
        var occupancy = await user.GetPageAsync($"/Occupancy?site={site.SiteId}&floor={site.FloorId}&date={DayText}");

        foreach (var html in new[] { booking, occupancy })
        {
            Assert.Single(MarkerCodes(html));
            var marker = MarkerElement().Match(html);
            Assert.True(marker.Success, "plan marker missing");
            Assert.Equal(showLabels ? "D01" : string.Empty, marker.Groups["text"].Value);
            Assert.Equal(!showLabels, marker.Groups["class"].Value.Contains("is-unlabelled", StringComparison.Ordinal));
            Assert.Contains("D01: Free", marker.Value, StringComparison.Ordinal); // the code stays in the title / accessible name
        }

        // The editor always shows the codes (rendered by floor-plan-editor.js from the desk list).
        Assert.Contains("\"code\":\"D01\"", await admin.GetPageAsync(PlanPath(site)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BookingPage_FloorWithoutPlan_ShowsOnlyTheGrid()
    {
        var site = await NewSiteAsync();
        using var user = new PageClient(factory, User);

        var html = await user.GetPageAsync($"/?floor={site.FloorId}&date={DayText}");

        Assert.DoesNotContain("data-testid=\"floor-plan\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("/js/floor-plan", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OccupancyPage_ShowsThePlanWithReadOnlyMarkers()
    {
        var site = await NewSiteAsync();
        using var admin = new PageClient(factory, site.Admin);
        await UploadAsync(admin, site, TestImages.Png(400, 300));
        await SaveLayoutAsync(admin, site, Layout(desks: [(site.DeskIds[0], 0.5, 0.5)]));
        using var user = new PageClient(factory, User);

        var html = await user.GetPageAsync($"/Occupancy?site={site.SiteId}&floor={site.FloorId}&date={DayText}");

        Assert.Contains("data-testid=\"floor-plan\"", html, StringComparison.Ordinal);
        Assert.Single(MarkerCodes(html));
        Assert.Contains("role=\"img\" aria-label=\"D01: Free\"", html, StringComparison.Ordinal);
    }

    // ---- clean-up -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task DeletingADesk_RemovesItsPlacement_DeletingThePlan_RemovesEverything()
    {
        var site = await NewSiteAsync(deskCount: 2);
        using var client = new PageClient(factory, site.Admin);
        await UploadAsync(client, site, TestImages.Png(400, 300));
        await SaveLayoutAsync(client, site, Layout(
            desks: [(site.DeskIds[0], 0.1, 0.1), (site.DeskIds[1], 0.2, 0.2)],
            areas: [(site.AreaId, 0.1, 0.1, 0.3, 0.3)]));

        var areaPage = await client.GetPageAsync($"/Admin/Sites/Areas/Details/{site.AreaId}");
        var deleteDesk = await client.PostAsync($"/Admin/Sites/Areas/Details/{site.AreaId}?handler=DeleteChild&childId={site.DeskIds[0]}", areaPage);
        Assert.Equal(HttpStatusCode.Redirect, deleteDesk.Status);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == site.DeskIds[0])));
        Assert.False(await QueryAsync(db => db.FloorPlanDesks.AnyAsync(p => p.DeskId == site.DeskIds[0])));

        var planPage = await client.GetPageAsync(PlanPath(site));
        var deletePlan = await client.PostAsync($"{PlanPath(site)}?handler=Delete", planPage);
        Assert.Equal(HttpStatusCode.Redirect, deletePlan.Status);
        var planId = (await AuditAsyncByType(nameof(FloorPlan), site.SiteId)).Single(a => a.Action == AuditActions.Deleted).EntityId;
        Assert.False(await QueryAsync(db => db.FloorPlans.AnyAsync(p => p.FloorId == site.FloorId)));
        Assert.False(await QueryAsync(db => db.FloorPlanImages.AnyAsync(i => i.FloorPlanId == Guid.Parse(planId))));
        Assert.False(await QueryAsync(db => db.FloorPlanDesks.AnyAsync(p => p.DeskId == site.DeskIds[1])));
        Assert.False(await QueryAsync(db => db.FloorPlanAreas.AnyAsync(s => s.AreaId == site.AreaId)));
    }

    [Fact]
    public async Task DeletingAnEmptyFloor_RemovesItsPlan()
    {
        var site = await NewSiteAsync(deskCount: 0);
        var floorId = await AddAsync(db => Floor.Create(site.BuildingId, "Empty " + TestData.UniqueSuffix()));
        using var client = new PageClient(factory, site.Admin);
        var planPage = await client.GetPageAsync($"/Admin/Sites/Floors/Plan/{floorId}");
        Assert.Equal(HttpStatusCode.Redirect,
            (await client.PostFileAsync($"/Admin/Sites/Floors/Plan/{floorId}?handler=Upload", planPage, "file", "plan.png", TestImages.Png(100, 100), "image/png")).Status);
        Assert.True(await QueryAsync(db => db.FloorPlans.AnyAsync(p => p.FloorId == floorId)));

        var buildingPage = await client.GetPageAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}");
        var delete = await client.PostAsync($"/Admin/Sites/Buildings/Details/{site.BuildingId}?handler=DeleteChild&childId={floorId}", buildingPage);

        Assert.Equal(HttpStatusCode.Redirect, delete.Status);
        Assert.False(await QueryAsync(db => db.Floors.AnyAsync(f => f.Id == floorId)));
        Assert.False(await QueryAsync(db => db.FloorPlans.AnyAsync(p => p.FloorId == floorId)));
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record TestSite(Guid SiteId, Guid BuildingId, Guid FloorId, Guid AreaId, IReadOnlyList<Guid> DeskIds, string Admin);

    private static string PlanPath(TestSite site) => $"/Admin/Sites/Floors/Plan/{site.FloorId}";

    private async Task<TestSite> NewSiteAsync(int deskCount = 2)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, area, desks) = TestData.AddSiteWithDesks(db, deskCount);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Open));
        var user = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteAdmin(user.Id, site.Id));
        await db.SaveChangesAsync();

        var floor = await db.Floors.AsNoTracking().SingleAsync(f => f.Id == area.FloorId);
        return new TestSite(site.Id, floor.BuildingId, floor.Id, area.Id, [.. desks.Select(d => d.Id)], user.DomainUsername);
    }

    private static async Task UploadAsync(PageClient client, TestSite site, byte[] png)
    {
        var page = await client.GetPageAsync(PlanPath(site));
        var post = await client.PostFileAsync($"{PlanPath(site)}?handler=Upload", page, "file", "plan.png", png, "image/png");
        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Contains("Floor plan image saved.", await client.GetPageAsync(PlanPath(site)), StringComparison.Ordinal);
    }

    /// <summary>Saves a layout with the editor's current row version; returns the page shown afterwards (with the toast).</summary>
    private static async Task<string> SaveLayoutAsync(PageClient client, TestSite site, string layoutJson)
    {
        var page = await client.GetPageAsync(PlanPath(site));
        var post = await client.PostAsync($"{PlanPath(site)}?handler=SaveLayout", page, ("layout", layoutJson), ("rowVersion", RowVersionOf(page)));
        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        return await client.GetPageAsync(PlanPath(site));
    }

    private static string Layout(
        IEnumerable<(Guid Id, double X, double Y)>? desks = null,
        IEnumerable<(Guid Id, double X, double Y, double W, double H)>? areas = null) =>
        JsonSerializer.Serialize(new
        {
            desks = (desks ?? []).Select(d => new { id = d.Id, x = d.X, y = d.Y }),
            areas = (areas ?? []).Select(a => new { id = a.Id, x = a.X, y = a.Y, w = a.W, h = a.H }),
        });

    private static string ShapeLayout(params (Guid Id, double X, double Y, double? W, double? H, double? R)[] desks) =>
        JsonSerializer.Serialize(new
        {
            desks = desks.Select(d => new { id = d.Id, x = d.X, y = d.Y, w = d.W, h = d.H, r = d.R }),
            areas = Array.Empty<object>(),
        });

    private static string RowVersionOf(string html)
    {
        var value = RowVersionField().Match(html).Groups["v"].Value;
        Assert.False(string.IsNullOrEmpty(value), "rowVersion field missing");
        return value;
    }

    private static List<string> MarkerCodes(string html) =>
        [.. PlanMarker().Matches(html).Select(m => m.Groups["code"].Value)];

    private async Task<Guid> AddAsync<T>(Func<AppDbContext, T> create)
        where T : Domain.Common.Entity
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var entity = create(db);
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity.Id;
    }

    private async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await query(db);
    }

    private Task<List<AuditEntry>> AuditAsync(Guid entityId) =>
        QueryAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.EntityId == entityId.ToString()).OrderBy(a => a.Id).ToListAsync());

    private Task<List<AuditEntry>> AuditAsyncByType(string entityType, Guid siteId) =>
        QueryAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.EntityType == entityType && a.SiteId == siteId).OrderBy(a => a.Id).ToListAsync());

    [GeneratedRegex("""name="rowVersion" value="(?<v>[^"]*)""")]
    private static partial Regex RowVersionField();

    [GeneratedRegex("""data-testid="plan-desk" data-desk-code="(?<code>[^"]+)""")]
    private static partial Regex PlanMarker();

    [GeneratedRegex("""<(?:a|span) class="(?<class>ob-plan-desk[^"]*)"[^>]*data-testid="plan-desk"[^>]*>(?<text>[^<]*)</""")]
    private static partial Regex MarkerElement();
}
