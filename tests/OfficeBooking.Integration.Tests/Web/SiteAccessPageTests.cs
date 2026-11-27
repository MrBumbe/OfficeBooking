using System.Net;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Users;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// "Who can book" page and home site (T17k, ADR-046): who may open the page (allowed + forbidden), a grant added there
/// takes effect at once (cache invalidation) on the booking page, and the profile's home site is limited to reachable
/// sites.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class SiteAccessPageTests(PostgresWebApplicationFactory factory)
{
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    [Fact]
    public async Task Page_IsOpenToTheSitesAdminAndGlobalAdmin_ForbiddenForOthers()
    {
        var site = await NewClosedSiteAsync();
        var other = await NewClosedSiteAsync();
        var path = $"/Admin/Sites/{site.SiteId}/BookingAccess";

        using var admin = new PageClient(factory, site.Admin);
        using var global = new PageClient(factory, GlobalAdmin);
        using var otherAdmin = new PageClient(factory, other.Admin);
        using var manager = new PageClient(factory, site.Manager);
        using var user = new PageClient(factory, site.User);

        var page = await admin.GetPageAsync(path);
        Assert.Contains("data-testid=\"booking-access-closed\"", page, StringComparison.Ordinal); // nobody yet
        Assert.Equal(HttpStatusCode.OK, (await global.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherAdmin.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync(path)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(path)).Status);
        Assert.Contains("data-testid=\"site-booking-access\"", await admin.GetPageAsync($"/Admin/Sites/Details/{site.SiteId}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddingAPerson_OpensTheSiteForThem_AtOnce_RemovingClosesItAgain()
    {
        var site = await NewClosedSiteAsync();
        using var user = new PageClient(factory, site.User);
        var before = await user.GetPageAsync($"/?site={site.SiteId}");
        Assert.DoesNotContain(site.SiteName, before, StringComparison.Ordinal);

        using var admin = new PageClient(factory, site.Admin);
        var path = $"/Admin/Sites/{site.SiteId}/BookingAccess";
        var page = await admin.GetPageAsync(path);
        var added = await admin.PostAsync($"{path}?handler=AddUser", page, ("AddUser.Username", site.User), ("AddUser.LastDay", ""));
        Assert.Equal(HttpStatusCode.Redirect, added.Status);
        var listed = await admin.GetPageAsync(path);
        Assert.Contains("can now book on this site until further notice.", listed, StringComparison.Ordinal);
        Assert.Contains(">Until further notice<", listed, StringComparison.Ordinal);

        var after = await user.GetPageAsync($"/?site={site.SiteId}");
        Assert.Contains(site.SiteName, after, StringComparison.Ordinal);

        var grantId = await QueryAsync(db => db.SiteAccessGrants.Where(g => g.SiteId == site.SiteId).Select(g => g.Id).SingleAsync());
        var removed = await admin.PostAsync($"{path}?handler=Remove&grantId={grantId}", listed, ("cancelBookings", "false"));
        Assert.Equal(HttpStatusCode.Redirect, removed.Status);
        Assert.DoesNotContain(site.SiteName, await user.GetPageAsync($"/?site={site.SiteId}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GrantOfAnotherSite_CannotBeChangedThroughThisSitesPage()
    {
        var site = await NewClosedSiteAsync();
        var other = await NewClosedSiteAsync();
        await AddGrantAsync(SiteAccessGrant.ForUser(other.SiteId, other.UserId));
        var foreignGrant = await QueryAsync(db => db.SiteAccessGrants.Where(g => g.SiteId == other.SiteId).Select(g => g.Id).SingleAsync());
        using var admin = new PageClient(factory, site.Admin);
        var path = $"/Admin/Sites/{site.SiteId}/BookingAccess";
        var page = await admin.GetPageAsync(path);

        var removed = await admin.PostAsync($"{path}?handler=Remove&grantId={foreignGrant}", page, ("cancelBookings", "true"));

        Assert.Equal(HttpStatusCode.NotFound, removed.Status);
        Assert.True(await QueryAsync(db => db.SiteAccessGrants.AnyAsync(g => g.Id == foreignGrant)));
    }

    [Fact]
    public async Task Profile_WithSeveralSites_SavesTheHomeSite_OnlyAReachableOne()
    {
        var site = await NewClosedSiteAsync();
        var closed = await NewClosedSiteAsync();
        await NewClosedSiteAsync(openToEveryone: true);
        await AddGrantAsync(SiteAccessGrant.ForUser(site.SiteId, site.UserId));
        using var user = new PageClient(factory, site.User);

        // The user also reaches the test sites open to "Domain Users", so the profile offers a choice.
        var profile = await user.GetPageAsync("/Profile");
        Assert.Contains("data-testid=\"profile-home-site\"", profile, StringComparison.Ordinal);
        Assert.DoesNotContain(closed.SiteName, profile, StringComparison.Ordinal);

        var saved = await user.PostAsync("/Profile?handler=HomeSite", profile, ("siteId", site.SiteId.ToString()));
        Assert.Equal(HttpStatusCode.Redirect, saved.Status);
        Assert.Contains("Home site saved.", await user.GetPageAsync("/Profile"), StringComparison.Ordinal);

        var refused = await user.PostAsync("/Profile?handler=HomeSite", profile, ("siteId", closed.SiteId.ToString()));
        Assert.Equal(HttpStatusCode.Redirect, refused.Status);
        Assert.Contains("Choose one of the sites you can book on.", await user.GetPageAsync("/Profile"), StringComparison.Ordinal);
        Assert.Equal(site.SiteId, await QueryAsync(db => db.Users.Where(u => u.Id == site.UserId).Select(u => u.HomeSiteId).SingleAsync()));

        // Booking opens on the home site.
        Assert.Contains($"<option value=\"{site.SiteId}\" selected=\"selected\">", await user.GetPageAsync("/"), StringComparison.Ordinal);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private sealed record TestSite(Guid SiteId, string SiteName, string Admin, string Manager, string User, Guid UserId);

    /// <summary>A site without access grants, with a Site Admin, a Site Manager and a regular user.</summary>
    private async Task<TestSite> NewClosedSiteAsync(bool openToEveryone = false)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, _) = TestData.AddSiteWithDesks(db, 2);
        foreach (var grant in db.SiteAccessGrants.Local.Where(g => g.SiteId == site.Id && !openToEveryone).ToList())
        {
            db.SiteAccessGrants.Remove(grant);
        }

        var admin = TestData.AddUser(db);
        var manager = TestData.AddUser(db);
        var user = TestData.AddUser(db);
        db.UserRoleAssignments.AddRange(
            UserRoleAssignment.GrantSiteAdmin(admin.Id, site.Id),
            UserRoleAssignment.GrantSiteManager(manager.Id, site.Id));
        await db.SaveChangesAsync();
        return new TestSite(site.Id, site.Name, admin.DomainUsername, manager.DomainUsername, user.DomainUsername, user.Id);
    }

    private async Task AddGrantAsync(SiteAccessGrant grant)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.SiteAccessGrants.Add(grant);
        await db.SaveChangesAsync();
    }

    private async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await query(db);
    }
}
