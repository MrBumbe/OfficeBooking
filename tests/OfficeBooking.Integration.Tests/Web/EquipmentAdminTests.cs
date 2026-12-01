using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Desk equipment tags + desk notes (T17f): tag admin per site (allowed/forbidden, duplicates, delete vs. deactivate),
/// tagging desks on the desk form (cross-site and inactive tags rejected, audit) and the details shown in the booking dialog.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class EquipmentAdminTests(PostgresWebApplicationFactory factory)
{
    private const string User = "DOMAIN\\test.user1";

    // ---- tag list ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EquipmentPage_AllowedForSiteAdmin_ForbiddenForManagerForeignAdminAndUsers()
    {
        var site = await NewSiteAsync();
        var other = await NewSiteAsync();
        await AddTagAsync(site.SiteId, "Dual monitors");

        using var admin = new PageClient(factory, site.Admin);
        using var manager = new PageClient(factory, site.Manager);
        using var foreign = new PageClient(factory, other.Admin);
        using var user = new PageClient(factory, User);

        var page = await admin.GetPageAsync($"/Admin/Sites/{site.SiteId}/Equipment");
        Assert.Contains("data-tag-name=\"Dual monitors\"", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync($"/Admin/Sites/{site.SiteId}/Equipment")).Status); // ADR-053
        Assert.Equal(HttpStatusCode.Forbidden, (await foreign.GetAsync($"/Admin/Sites/{site.SiteId}/Equipment")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync($"/Admin/Sites/{site.SiteId}/Equipment")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/Admin/Sites/{Guid.CreateVersion7()}/Equipment")).Status);

        // Site details links to the list.
        Assert.Contains("data-testid=\"site-equipment\"", await admin.GetPageAsync($"/Admin/Sites/Details/{site.SiteId}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateTag_SiteAdmin_CreatesAuditedTag_AndRejectsCaseInsensitiveDuplicate_SiteManagerIsForbidden()
    {
        var site = await NewSiteAsync();
        using var client = new PageClient(factory, site.Admin);
        using var manager = new PageClient(factory, site.Manager);
        var page = await client.GetPageAsync($"/Admin/Sites/{site.SiteId}/Equipment");

        var byManager = await manager.PostAsync($"/Admin/Sites/{site.SiteId}/Equipment", await manager.GetPageAsync("/"),
            ("Input.Name", "Manager tag"), ("Input.SortOrder", "0"));
        var post = await client.PostAsync($"/Admin/Sites/{site.SiteId}/Equipment", page, ("Input.Name", " Docking station "), ("Input.SortOrder", "5"));
        var duplicate = await client.PostAsync($"/Admin/Sites/{site.SiteId}/Equipment", page, ("Input.Name", "DOCKING STATION"), ("Input.SortOrder", "0"));

        Assert.Equal(HttpStatusCode.Forbidden, byManager.Status);

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        var tag = await QueryAsync(db => db.EquipmentTags.SingleAsync(t => t.SiteId == site.SiteId));
        Assert.Equal("Docking station", tag.Name);
        Assert.Equal(5, tag.SortOrder);
        Assert.Equal(HttpStatusCode.OK, duplicate.Status);
        Assert.Contains("Another equipment tag on this site already has this name.", duplicate.Html, StringComparison.Ordinal);

        var audit = Assert.Single(await AuditAsync(tag.Id));
        Assert.Equal(AuditActions.Created, audit.Action);
        Assert.Equal(site.SiteId, audit.SiteId);
        Assert.Equal(site.Admin, audit.Username);
    }

    [Fact]
    public async Task CreateTag_OnAnotherSite_IsForbidden_SameNameOnOtherSiteIsAllowed()
    {
        var site = await NewSiteAsync();
        var other = await NewSiteAsync();
        await AddTagAsync(site.SiteId, "Standing desk");
        using var foreign = new PageClient(factory, other.Admin);
        var tokenSource = await foreign.GetPageAsync($"/Admin/Sites/{other.SiteId}/Equipment");

        var intrusion = await foreign.PostAsync($"/Admin/Sites/{site.SiteId}/Equipment", tokenSource, ("Input.Name", "Intruder"), ("Input.SortOrder", "0"));
        var own = await foreign.PostAsync($"/Admin/Sites/{other.SiteId}/Equipment", tokenSource, ("Input.Name", "Standing desk"), ("Input.SortOrder", "0"));

        Assert.Equal(HttpStatusCode.Forbidden, intrusion.Status);
        Assert.False(await QueryAsync(db => db.EquipmentTags.AnyAsync(t => t.Name == "Intruder" && t.SiteId == site.SiteId)));
        Assert.Equal(HttpStatusCode.Redirect, own.Status); // names are unique per site only
    }

    [Fact]
    public async Task EditTag_Renames_ForeignAdminIsForbidden_StaleVersionConflicts()
    {
        var site = await NewSiteAsync();
        var other = await NewSiteAsync();
        var tagId = await AddTagAsync(site.SiteId, "Monitor");
        using var client = new PageClient(factory, site.Admin);
        using var foreign = new PageClient(factory, other.Admin);

        var form = await client.GetPageAsync($"/Admin/Sites/Equipment/{tagId}/Edit");
        Assert.Equal(HttpStatusCode.Forbidden, (await foreign.GetAsync($"/Admin/Sites/Equipment/{tagId}/Edit")).Status);

        var save = await client.PostAsync($"/Admin/Sites/Equipment/{tagId}/Edit", form,
            ("Input.Name", "Dual monitors"), ("Input.SortOrder", "1"), ("RowVersion", PageClient.RowVersionIn(form)));
        var stale = await client.PostAsync($"/Admin/Sites/Equipment/{tagId}/Edit", form,
            ("Input.Name", "Triple monitors"), ("Input.SortOrder", "1"), ("RowVersion", PageClient.RowVersionIn(form)));

        Assert.Equal(HttpStatusCode.Redirect, save.Status);
        Assert.Equal($"/Admin/Sites/{site.SiteId}/Equipment", save.Location);
        Assert.Equal(HttpStatusCode.OK, stale.Status);
        Assert.Contains("data-testid=\"reload\"", stale.Html, StringComparison.Ordinal);
        Assert.Equal("Dual monitors", (await QueryAsync(db => db.EquipmentTags.SingleAsync(t => t.Id == tagId))).Name);
    }

    [Fact]
    public async Task DeleteTag_UnusedIsDeleted_UsedIsRefused_ButCanBeDeactivatedAndReactivated()
    {
        var site = await NewSiteAsync();
        var unused = await AddTagAsync(site.SiteId, "Unused");
        var used = await AddTagAsync(site.SiteId, "Used");
        await AddAsync(_ => DeskEquipment.Create(site.DeskIds[0], used));
        using var client = new PageClient(factory, site.Admin);
        var page = await client.GetPageAsync($"/Admin/Sites/{site.SiteId}/Equipment");
        var url = $"/Admin/Sites/{site.SiteId}/Equipment";

        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"{url}?handler=Delete&tagId={unused}", page)).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"{url}?handler=Delete&tagId={used}", page)).Status);
        var afterDelete = await client.GetPageAsync(url);
        Assert.Contains("Desks use this equipment tag. Deactivate it instead", afterDelete, StringComparison.Ordinal);

        Assert.False(await QueryAsync(db => db.EquipmentTags.AnyAsync(t => t.Id == unused)));
        Assert.Equal(AuditActions.Deleted, (await AuditAsync(unused)).Last().Action);
        Assert.True(await QueryAsync(db => db.EquipmentTags.AnyAsync(t => t.Id == used)));

        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"{url}?handler=Deactivate&tagId={used}", page)).Status);
        Assert.False((await QueryAsync(db => db.EquipmentTags.SingleAsync(t => t.Id == used))).IsActive);
        Assert.Equal(AuditActions.Deactivated, (await AuditAsync(used)).Last().Action);
        Assert.True(await QueryAsync(db => db.DeskEquipment.AnyAsync(e => e.EquipmentTagId == used))); // desks keep it

        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"{url}?handler=Reactivate&tagId={used}", page)).Status);
        Assert.True((await QueryAsync(db => db.EquipmentTags.SingleAsync(t => t.Id == used))).IsActive);
    }

    [Fact]
    public async Task TagActions_ForForeignAdmin_AreForbidden()
    {
        var site = await NewSiteAsync();
        var other = await NewSiteAsync();
        var tagId = await AddTagAsync(site.SiteId, "Headset");
        using var foreign = new PageClient(factory, other.Admin);
        var tokenSource = await foreign.GetPageAsync($"/Admin/Sites/{other.SiteId}/Equipment");

        // The route's site is the foreign admin's own – the tag's stored site decides.
        foreach (var handler in new[] { "Delete", "Deactivate" })
        {
            var post = await foreign.PostAsync($"/Admin/Sites/{other.SiteId}/Equipment?handler={handler}&tagId={tagId}", tokenSource);
            Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        }

        var tag = await QueryAsync(db => db.EquipmentTags.SingleAsync(t => t.Id == tagId));
        Assert.True(tag.IsActive);
    }

    // ---- desk form -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task EditDesk_SetsTagsAndNote_Audited_AndUntickRemoves()
    {
        var site = await NewSiteAsync();
        var monitors = await AddTagAsync(site.SiteId, "Dual monitors");
        var dock = await AddTagAsync(site.SiteId, "Docking station");
        var deskId = site.DeskIds[0];
        using var client = new PageClient(factory, site.Admin);
        using var manager = new PageClient(factory, site.Manager);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync($"/Admin/Sites/Desks/Edit/{deskId}")).Status); // ADR-053

        var form = await client.GetPageAsync($"/Admin/Sites/Desks/Edit/{deskId}");
        Assert.Contains($"value=\"{monitors}\"", form, StringComparison.Ordinal);
        var save = await PostDeskAsync(client, deskId, form, "Window seat\r\nQuiet zone", monitors, dock);
        Assert.Equal(HttpStatusCode.Redirect, save.Status);

        var desk = await QueryAsync(db => db.Desks.SingleAsync(d => d.Id == deskId));
        Assert.Equal("Window seat\nQuiet zone", desk.Note);
        var assigned = await QueryAsync(db => db.DeskEquipment.Where(e => e.DeskId == deskId).ToListAsync());
        Assert.Equal(2, assigned.Count);
        var created = Assert.Single(await AuditAsync(assigned.Single(e => e.EquipmentTagId == dock).Id));
        Assert.Equal(AuditActions.Created, created.Action);
        Assert.Equal(site.SiteId, created.SiteId);

        var area = await client.GetPageAsync($"/Admin/Sites/Areas/Details/{site.AreaId}");
        Assert.Contains("Docking station, Dual monitors", area, StringComparison.Ordinal); // sort order 0, then name

        var form2 = await client.GetPageAsync($"/Admin/Sites/Desks/Edit/{deskId}");
        Assert.Equal(HttpStatusCode.Redirect, (await PostDeskAsync(client, deskId, form2, null, monitors)).Status);
        var remaining = Assert.Single(await QueryAsync(db => db.DeskEquipment.Where(e => e.DeskId == deskId).ToListAsync()));
        Assert.Equal(monitors, remaining.EquipmentTagId);
        Assert.Null((await QueryAsync(db => db.Desks.SingleAsync(d => d.Id == deskId))).Note);
        var removedId = assigned.Single(e => e.EquipmentTagId == dock).Id;
        Assert.Equal(AuditActions.Deleted, (await AuditAsync(removedId)).Last().Action);
    }

    [Fact]
    public async Task EditDesk_RejectsTagOfAnotherSite_AndNewInactiveTag_ButKeepsExistingInactiveTag()
    {
        var site = await NewSiteAsync();
        var other = await NewSiteAsync();
        var foreignTag = await AddTagAsync(other.SiteId, "Foreign");
        var kept = await AddTagAsync(site.SiteId, "Kept", active: false);
        var newInactive = await AddTagAsync(site.SiteId, "Retired", active: false);
        var deskId = site.DeskIds[0];
        await AddAsync(_ => DeskEquipment.Create(deskId, kept));
        using var client = new PageClient(factory, site.Admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Desks/Edit/{deskId}");
        Assert.Contains("Kept (inactive)", form, StringComparison.Ordinal);       // the desk's inactive tag is listed
        Assert.DoesNotContain("Retired", form, StringComparison.Ordinal);         // other inactive tags are not offered
        Assert.DoesNotContain(foreignTag.ToString(), form, StringComparison.Ordinal);

        var crossSite = await PostDeskAsync(client, deskId, form, null, kept, foreignTag);
        var inactive = await PostDeskAsync(client, deskId, form, null, kept, newInactive);
        var keep = await PostDeskAsync(client, deskId, form, "ok", kept);

        Assert.Equal(HttpStatusCode.OK, crossSite.Status);
        Assert.Contains("Select equipment from this desk&#x27;s site.", crossSite.Html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, inactive.Status);
        Assert.Contains("Inactive equipment tags cannot be added to a desk.", inactive.Html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, keep.Status);
        var tags = await QueryAsync(db => db.DeskEquipment.Where(e => e.DeskId == deskId).Select(e => e.EquipmentTagId).ToListAsync());
        Assert.Equal([kept], tags);
    }

    [Fact]
    public async Task CreateDesk_WithTags_AndDeleteDesk_RemovesItsTags()
    {
        var site = await NewSiteAsync();
        var tag = await AddTagAsync(site.SiteId, "Height-adjustable");
        using var client = new PageClient(factory, site.Admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Create");
        Assert.Contains("data-tag-name=\"Height-adjustable\"", form, StringComparison.Ordinal);

        var post = await client.PostAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Create", form,
            ("Input.Code", "N01"), ("Input.IsBookable", "true"), ("Input.Note", "By the window"), ("Input.EquipmentTagIds", tag.ToString()));
        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        var desk = await QueryAsync(db => db.Desks.SingleAsync(d => d.SiteId == site.SiteId && d.Code == "N01"));
        Assert.Equal("By the window", desk.Note);
        Assert.True(await QueryAsync(db => db.DeskEquipment.AnyAsync(e => e.DeskId == desk.Id && e.EquipmentTagId == tag)));

        var area = await client.GetPageAsync($"/Admin/Sites/Areas/Details/{site.AreaId}");
        var delete = await client.PostAsync($"/Admin/Sites/Areas/Details/{site.AreaId}?handler=DeleteChild&childId={desk.Id}", area);
        Assert.Equal(HttpStatusCode.Redirect, delete.Status);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.Id == desk.Id)));
        Assert.False(await QueryAsync(db => db.DeskEquipment.AnyAsync(e => e.DeskId == desk.Id)));
    }

    [Fact]
    public async Task CreateDesk_WithTagOfAnotherSite_IsRejected()
    {
        var site = await NewSiteAsync();
        var other = await NewSiteAsync();
        var foreignTag = await AddTagAsync(other.SiteId, "Foreign");
        using var client = new PageClient(factory, site.Admin);
        var form = await client.GetPageAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Create");

        var post = await client.PostAsync($"/Admin/Sites/Areas/{site.AreaId}/Desks/Create", form,
            ("Input.Code", "X01"), ("Input.IsBookable", "true"), ("Input.EquipmentTagIds", foreignTag.ToString()));

        Assert.Equal(HttpStatusCode.OK, post.Status);
        Assert.False(await QueryAsync(db => db.Desks.AnyAsync(d => d.SiteId == site.SiteId && d.Code == "X01")));
    }

    // ---- booking dialog ------------------------------------------------------------------------------------------

    [Fact]
    public async Task BookingPage_ShowsDetailsOfEveryDesk_ActiveTagsOnly_NoteSafelyEncoded()
    {
        var site = await NewSiteAsync(deskCount: 2);
        var shown = await AddTagAsync(site.SiteId, "Dual monitors");
        var hidden = await AddTagAsync(site.SiteId, "Old dock", active: false);
        await AddAsync(_ => DeskEquipment.Create(site.DeskIds[1], shown));
        await AddAsync(_ => DeskEquipment.Create(site.DeskIds[1], hidden));
        await UpdateDeskAsync(site.DeskIds[1], d => d.SetNote("Near the </script><b>printer</b> & \"exit\""));
        var booker = await AddUserAsync();
        await AddAsync(_ => Booking.Create(site.DeskIds[1], booker, Tomorrow.Start, Tomorrow.End, Tomorrow.Start.AddDays(-2)));
        using var client = new PageClient(factory, User);

        var html = await client.GetPageAsync($"/?floor={site.FloorId}&date={Tomorrow.Date}&slot=FullDay");

        var data = DetailsBlock(html);
        Assert.Contains("\"label\":\"D02\"", data, StringComparison.Ordinal);
        Assert.Contains("\"equipment\":[\"Dual monitors\"]", data, StringComparison.Ordinal);
        Assert.DoesNotContain("Old dock", data, StringComparison.Ordinal);
        Assert.DoesNotContain("<", data, StringComparison.Ordinal);                // <, > and & are escaped in the data block
        Assert.Contains("\\u003C/script\\u003E", data, StringComparison.Ordinal);
        Assert.Contains("\"statusText\":\"Booked\"", data, StringComparison.Ordinal);
        Assert.Contains("\"equipment\":[]", data, StringComparison.Ordinal);         // D01 has only basic details
        Assert.Contains("data-testid=\"book-modal\"", html, StringComparison.Ordinal);

        // A booked desk opens the dialog with details only (button, no booking link).
        Assert.Contains($"data-ob-desk=\"{site.DeskIds[1]}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"data-ob-book=\"{site.DeskIds[1]}\"", html, StringComparison.Ordinal);
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    private static readonly (string Date, DateTimeOffset Start, DateTimeOffset End) Tomorrow = TomorrowOnSite();

    private static (string, DateTimeOffset, DateTimeOffset) TomorrowOnSite()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime).AddDays(1);
        var start = day.ToDateTime(new TimeOnly(9, 0));
        var startUtc = new DateTimeOffset(start, zone.GetUtcOffset(start));
        return (day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), startUtc.ToUniversalTime(), startUtc.AddHours(2).ToUniversalTime());
    }

    private static string DetailsBlock(string html)
    {
        const string open = "<script type=\"application/json\" id=\"ob-desk-details\">";
        var start = html.IndexOf(open, StringComparison.Ordinal);
        Assert.True(start >= 0, "desk details data block missing");
        start += open.Length;
        return html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)];
    }

    private static Task<PostResult> PostDeskAsync(PageClient client, Guid deskId, string form, string? note, params Guid[] tagIds)
    {
        var fields = new List<(string, string)>
        {
            ("Input.Code", "D01"), ("Input.AreaId", AreaIdIn(form)), ("Input.IsBookable", "true"),
            ("Input.Note", note ?? string.Empty), ("RowVersion", PageClient.RowVersionIn(form)),
        };
        fields.AddRange(tagIds.Select(id => ("Input.EquipmentTagIds", id.ToString())));
        return client.PostAsync($"/Admin/Sites/Desks/Edit/{deskId}", form, [.. fields]);
    }

    private static string AreaIdIn(string html)
    {
        var marker = "selected=\"selected\" value=\"";
        var i = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(i >= 0, "selected area missing");
        i += marker.Length;
        return html[i..html.IndexOf('"', i)];
    }

    private async Task<TestSite> NewSiteAsync(int deskCount = 1)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, area, desks) = TestData.AddSiteWithDesks(db, deskCount);
        var admin = TestData.AddUser(db);
        var manager = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteAdmin(admin.Id, site.Id));
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteManager(manager.Id, site.Id));
        await db.SaveChangesAsync();
        return new TestSite(site.Id, area.FloorId, area.Id, [.. desks.Select(d => d.Id)], admin.DomainUsername, manager.DomainUsername);
    }

    private async Task<Guid> AddTagAsync(Guid siteId, string name, bool active = true)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var tag = EquipmentTag.Create(siteId, name);
        if (!active)
        {
            tag.Deactivate(TestData.Now);
        }

        db.EquipmentTags.Add(tag);
        await db.SaveChangesAsync();
        return tag.Id;
    }

    private async Task<Guid> AddUserAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = TestData.AddUser(db);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task UpdateDeskAsync(Guid deskId, Action<Desk> change)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        change(await db.Desks.SingleAsync(d => d.Id == deskId));
        await db.SaveChangesAsync();
    }

    private async Task AddAsync<T>(Func<AppDbContext, T> create)
        where T : Domain.Common.Entity
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.Add(create(db));
        await db.SaveChangesAsync();
    }

    private async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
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

    private sealed record TestSite(Guid SiteId, Guid FloorId, Guid AreaId, List<Guid> DeskIds, string Admin, string Manager);
}
