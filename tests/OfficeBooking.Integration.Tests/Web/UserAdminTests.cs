using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Admin: users &amp; roles (T13) – who may see/change what (allowed + forbidden), Site Manager scope, AD group mappings,
/// audit and immediate effect (cache invalidation on this server).
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class UserAdminTests(PostgresWebApplicationFactory factory)
{
    private const string User = "DOMAIN\\test.user1";
    private const string SiteAdminAlpha = "DOMAIN\\test.siteadmin.alpha";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    // ---- user list -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task UserList_IsForbiddenForRegularUserAndSiteManager()
    {
        var (_, manager) = await NewSiteWithAsync(AppRole.SiteManager);
        using var user = new PageClient(factory, User);
        using var siteManager = new PageClient(factory, manager);

        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/Admin/Users")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await siteManager.GetAsync("/Admin/Users")).Status);
    }

    [Theory]
    [InlineData(SiteAdminAlpha)]
    [InlineData(GlobalAdmin)]
    public async Task UserList_SearchFindsUsersByNameUsernameOrEmail(string viewer)
    {
        using var client = new PageClient(factory, viewer);

        var byName = await client.GetPageAsync("/Admin/Users?q=user%20two");
        var byUsername = await client.GetPageAsync("/Admin/Users?q=DOMAIN%5Ctest.user3");
        var byEmail = await client.GetPageAsync("/Admin/Users?q=test.newhire%40");

        Assert.Contains(">Test User Two<", byName, StringComparison.Ordinal);
        Assert.DoesNotContain(">Test User One<", byName, StringComparison.Ordinal);
        Assert.Contains(">Test User Three<", byUsername, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"users-empty\"", byEmail, StringComparison.Ordinal); // never signed in → not a user
    }

    [Fact]
    public async Task UserList_IsPaged()
    {
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            for (var i = 0; i < 30; i++)
            {
                TestData.AddUser(db);
            }

            await db.SaveChangesAsync();
        }

        using var client = new PageClient(factory, GlobalAdmin);
        var first = await client.GetPageAsync("/Admin/Users");
        var beyond = await client.GetPageAsync("/Admin/Users?p=9999");

        Assert.Equal(25, CountOf(first, "data-testid=\"user-row\""));
        Assert.Contains("data-testid=\"next-page\"", first, StringComparison.Ordinal);
        Assert.True(CountOf(beyond, "data-testid=\"user-row\"") > 0); // clamped to the last page
    }

    // ---- site roles for users ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public async Task SiteAdmin_GrantsBookingRoleOnOwnSite_AuditedAndEffectiveImmediately(AppRole role)
    {
        var (siteId, admin) = await NewSiteWithAsync(AppRole.SiteAdmin);
        var target = await NewUserAsync();
        using var adminClient = new PageClient(factory, admin);
        using var targetClient = new PageClient(factory, target.Username);
        Assert.Equal(HttpStatusCode.Forbidden, (await targetClient.GetAsync("/Admin")).Status); // provisions + caches

        var form = await adminClient.GetPageAsync($"/Admin/Users/Details/{target.Id}");
        var post = await adminClient.PostAsync($"/Admin/Users/Details/{target.Id}?handler=Grant", form,
            ("Grant.SiteId", siteId.ToString()), ("Grant.Role", role.ToString()));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        var assignment = await SingleAssignmentAsync(target.Id, siteId);
        Assert.Equal(role, assignment.Role);

        var audit = await AuditAsync(nameof(UserRoleAssignment), assignment.Id);
        Assert.Equal(AuditActions.Created, audit.Single().Action);
        Assert.Equal(siteId, audit.Single().SiteId);
        Assert.Equal(admin, audit.Single().Username);

        // No wait for the cache: the new role manages the site's bookings at once, but not its locations (ADR-053).
        Assert.Equal(HttpStatusCode.OK, (await targetClient.GetAsync("/Admin")).Status);
        Assert.Equal(HttpStatusCode.OK, (await targetClient.GetAsync($"/Admin/Bookings?site={siteId}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await targetClient.GetAsync($"/Admin/Sites/Details/{siteId}")).Status);
    }

    [Fact]
    public async Task SiteAdmin_CannotGrantRolesOnOtherSites()
    {
        var (_, admin) = await NewSiteWithAsync(AppRole.SiteAdmin);
        var target = await NewUserAsync();
        var alpha = await SiteIdAsync("ALPHA");
        using var client = new PageClient(factory, admin);
        var form = await client.GetPageAsync($"/Admin/Users/Details/{target.Id}");

        var post = await client.PostAsync($"/Admin/Users/Details/{target.Id}?handler=Grant", form,
            ("Grant.SiteId", alpha.ToString()), ("Grant.Role", nameof(AppRole.SiteAdmin)));

        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.Null(await FindAssignmentAsync(target.Id, alpha));
    }

    [Fact]
    public async Task GrantingTheOtherSiteRole_ReplacesTheFirst()
    {
        var (siteId, manager) = await NewSiteWithAsync(AppRole.SiteManager);
        var managerId = await UserIdAsync(manager);
        using var client = new PageClient(factory, GlobalAdmin);
        var form = await client.GetPageAsync($"/Admin/Users/Details/{managerId}");

        var post = await client.PostAsync($"/Admin/Users/Details/{managerId}?handler=Grant", form,
            ("Grant.SiteId", siteId.ToString()), ("Grant.Role", nameof(AppRole.SiteAdmin)));

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal(AppRole.SiteAdmin, (await SingleAssignmentAsync(managerId, siteId)).Role);
    }

    [Fact]
    public async Task SiteAdmin_RevokesRoleOnOwnSite_EffectiveImmediately_ButNotOnOtherSites()
    {
        var (siteId, admin) = await NewSiteWithAsync(AppRole.SiteAdmin);
        var manager = await NewUserAsync();
        var otherSiteManager = await NewUserAsync();
        var alpha = await SiteIdAsync("ALPHA");
        await GrantAsync(manager.Id, AppRole.SiteManager, siteId);
        await GrantAsync(otherSiteManager.Id, AppRole.SiteManager, alpha);
        using var managerClient = new PageClient(factory, manager.Username);
        Assert.Equal(HttpStatusCode.OK, (await managerClient.GetAsync("/Admin")).Status);

        using var client = new PageClient(factory, admin);
        var page = await client.GetPageAsync($"/Admin/Sites/{siteId}/Access");
        var assignment = await SingleAssignmentAsync(manager.Id, siteId);
        var revoke = await client.PostAsync($"/Admin/Sites/{siteId}/Access?handler=RemoveUser&assignmentId={assignment.Id}", page);

        var foreign = await SingleAssignmentAsync(otherSiteManager.Id, alpha);
        var userPage = await client.GetPageAsync($"/Admin/Users/Details/{otherSiteManager.Id}");
        var revokeForeign = await client.PostAsync($"/Admin/Users/Details/{otherSiteManager.Id}?handler=Revoke&assignmentId={foreign.Id}", userPage);

        Assert.Equal(HttpStatusCode.Redirect, revoke.Status);
        Assert.Null(await FindAssignmentAsync(manager.Id, siteId));
        Assert.Equal(AuditActions.Deleted, (await AuditAsync(nameof(UserRoleAssignment), assignment.Id)).Last().Action);
        Assert.Equal(HttpStatusCode.Forbidden, (await managerClient.GetAsync("/Admin")).Status);

        Assert.Equal(HttpStatusCode.NotFound, revokeForeign.Status); // not one of the roles this admin can see
        Assert.NotNull(await FindAssignmentAsync(otherSiteManager.Id, alpha));
        Assert.Contains("data-testid=\"hidden-roles\"", userPage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AccessPage_AddsUserByUsername_UnknownUsernameIsAFieldError()
    {
        var (siteId, admin) = await NewSiteWithAsync(AppRole.SiteAdmin);
        var target = await NewUserAsync();
        using var client = new PageClient(factory, admin);
        var page = await client.GetPageAsync($"/Admin/Sites/{siteId}/Access");

        var added = await client.PostAsync($"/Admin/Sites/{siteId}/Access?handler=AddUser", page,
            ("AddUser.Username", target.Username.ToUpperInvariant()), ("AddUser.Role", nameof(AppRole.SiteAdmin)));
        var unknown = await client.PostAsync($"/Admin/Sites/{siteId}/Access?handler=AddUser", page,
            ("AddUser.Username", "DOMAIN\\nobody.here"), ("AddUser.Role", nameof(AppRole.SiteAdmin)));

        Assert.True(added.Status == HttpStatusCode.Redirect, FormErrors(added.Html));
        Assert.Equal(AppRole.SiteAdmin, (await SingleAssignmentAsync(target.Id, siteId)).Role);
        Assert.Equal(HttpStatusCode.OK, unknown.Status);
        Assert.Contains("has used the app yet", unknown.Html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(User, HttpStatusCode.Forbidden)]
    [InlineData(SiteAdminAlpha, HttpStatusCode.Forbidden)] // another site's admin
    [InlineData(GlobalAdmin, HttpStatusCode.OK)]
    public async Task AccessPage_IsForSiteAdminsOfTheSiteAndGlobalAdmins(string viewer, HttpStatusCode expected)
    {
        var (siteId, admin) = await NewSiteWithAsync(AppRole.SiteAdmin);
        using var client = new PageClient(factory, viewer);
        using var ownAdmin = new PageClient(factory, admin);

        Assert.Equal(expected, (await client.GetAsync($"/Admin/Sites/{siteId}/Access")).Status);
        Assert.Equal(HttpStatusCode.OK, (await ownAdmin.GetAsync($"/Admin/Sites/{siteId}/Access")).Status);
    }

    // ---- Site Manager scope ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AppRole.SiteManager, "Site manager")]
    [InlineData(AppRole.PowerUser, "Power user")]
    public async Task BookingRoles_ManageBookings_ButNotLocationsSettingsPoliciesOrAccess(AppRole role, string label)
    {
        var (siteId, manager) = await NewSiteWithAsync(role);
        using var client = new PageClient(factory, manager);

        var admin = await client.GetPageAsync("/Admin");

        Assert.Contains($"data-testid=\"admin-role\">{label}<", admin, StringComparison.Ordinal);
        Assert.Contains("Site bookings", admin, StringComparison.Ordinal);
        Assert.Contains("Dashboard", admin, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/Admin/Sites\"", admin, StringComparison.Ordinal);
        Assert.DoesNotContain("Booking policies", admin, StringComparison.Ordinal);
        Assert.DoesNotContain("Users &amp; roles", admin, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Admin/Bookings?site={siteId}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Admin/Bookings/People?site={siteId}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Admin/Dashboard?site={siteId}")).Status);

        // Locations are Site Admin only since ADR-053.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Admin/Sites")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Sites/Details/{siteId}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Sites/{siteId}/Buildings/Create")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Sites/{siteId}/Equipment")).Status);
        var token = await client.GetPageAsync("/");
        var created = await client.PostAsync($"/Admin/Sites/{siteId}/Buildings/Create", token, ("Input.Name", "Manager House"), ("Input.SortOrder", "0"));
        Assert.Equal(HttpStatusCode.Forbidden, created.Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Sites/Edit/{siteId}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Policies/Site/{siteId}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Admin/Policies")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Admin/Sites/{siteId}/Access")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Admin/Users")).Status);

        var deactivate = await client.PostAsync($"/Admin/Sites/Details/{siteId}?handler=Deactivate", token);
        Assert.Equal(HttpStatusCode.Forbidden, deactivate.Status);
    }

    [Fact]
    public async Task SeveralSiteRolesOnOneSite_TheHighestWins()
    {
        // The service keeps one role per user and site, but AD groups can add a second one – simulated with two rows.
        var (siteId, username) = await NewSiteWithAsync(AppRole.PowerUser);
        await GrantAsync(await UserIdAsync(username), AppRole.SiteManager, siteId);
        using var client = new PageClient(factory, username);

        var admin = await client.GetPageAsync("/Admin");

        Assert.Contains("data-testid=\"admin-role\">Site manager<", admin, StringComparison.Ordinal);
        Assert.DoesNotContain("Power user", admin, StringComparison.Ordinal);
    }

    // ---- Global Admin --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GlobalAdminRole_OnlyGlobalAdminsGrantIt()
    {
        var target = await NewUserAsync();
        using var siteAdmin = new PageClient(factory, SiteAdminAlpha);
        using var global = new PageClient(factory, GlobalAdmin);
        var siteAdminPage = await siteAdmin.GetPageAsync($"/Admin/Users/Details/{target.Id}");
        var globalPage = await global.GetPageAsync($"/Admin/Users/Details/{target.Id}");

        var denied = await siteAdmin.PostAsync($"/Admin/Users/Details/{target.Id}?handler=GlobalAdmin&grant=true", siteAdminPage);
        Assert.Equal(HttpStatusCode.Forbidden, denied.Status);
        Assert.DoesNotContain("data-testid=\"global-admin-grant\"", siteAdminPage, StringComparison.Ordinal);
        Assert.False(await IsAssignedGlobalAdminAsync(target.Id));

        var granted = await global.PostAsync($"/Admin/Users/Details/{target.Id}?handler=GlobalAdmin&grant=true", globalPage);
        Assert.Equal(HttpStatusCode.Redirect, granted.Status);
        Assert.True(await IsAssignedGlobalAdminAsync(target.Id));
        using var targetClient = new PageClient(factory, target.Username);
        Assert.Equal(HttpStatusCode.OK, (await targetClient.GetAsync("/Admin/Settings")).Status);

        var revoked = await global.PostAsync($"/Admin/Users/Details/{target.Id}?handler=GlobalAdmin&grant=false", globalPage);
        Assert.Equal(HttpStatusCode.Redirect, revoked.Status); // other paths exist (config group, seeded admin)
        Assert.False(await IsAssignedGlobalAdminAsync(target.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await targetClient.GetAsync("/Admin/Settings")).Status);
    }

    [Theory]
    [InlineData(SiteAdminAlpha, HttpStatusCode.Forbidden)]
    [InlineData(GlobalAdmin, HttpStatusCode.OK)]
    public async Task GlobalAdminsPage_IsForGlobalAdminsOnly(string viewer, HttpStatusCode expected)
    {
        using var client = new PageClient(factory, viewer);

        var (status, html) = await client.GetAsync("/Admin/Users/GlobalAdmins");

        Assert.Equal(expected, status);
        if (expected == HttpStatusCode.OK)
        {
            Assert.Contains(PostgresWebApplicationFactory.GlobalAdminGroup, html, StringComparison.Ordinal); // read-only config group
        }
    }

    // ---- deactivation --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GlobalAdmin_DeactivatesUser_AuditedAndDeniedImmediately_ThenReactivates()
    {
        var target = await NewUserAsync();
        using var targetClient = new PageClient(factory, target.Username);
        Assert.Equal(HttpStatusCode.OK, (await targetClient.GetAsync("/")).Status);
        using var client = new PageClient(factory, GlobalAdmin);
        var page = await client.GetPageAsync($"/Admin/Users/Details/{target.Id}");

        var deactivated = await client.PostAsync($"/Admin/Users/Details/{target.Id}?handler=Deactivate", page);

        Assert.Equal(HttpStatusCode.Redirect, deactivated.Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await targetClient.GetAsync("/")).Status);
        var audit = (await AuditAsync(nameof(Domain.Users.User), target.Id)).Single();
        Assert.Equal(AuditActions.Deactivated, audit.Action);
        Assert.Contains("IsActive", audit.NewValues, StringComparison.Ordinal);
        Assert.DoesNotContain("LastSeenAt", audit.NewValues, StringComparison.Ordinal);

        var reactivated = await client.PostAsync($"/Admin/Users/Details/{target.Id}?handler=Reactivate", page);
        Assert.Equal(HttpStatusCode.Redirect, reactivated.Status);
        Assert.Equal(HttpStatusCode.OK, (await targetClient.GetAsync("/")).Status);
    }

    [Fact]
    public async Task Deactivation_IsForbiddenForSiteAdmins_AndNobodyDeactivatesThemselves()
    {
        var target = await NewUserAsync();
        var globalAdminId = await UserIdAsync(GlobalAdmin);
        using var siteAdmin = new PageClient(factory, SiteAdminAlpha);
        using var global = new PageClient(factory, GlobalAdmin);
        var siteAdminPage = await siteAdmin.GetPageAsync($"/Admin/Users/Details/{target.Id}");
        var ownPage = await global.GetPageAsync($"/Admin/Users/Details/{globalAdminId}");

        var byAdmin = await siteAdmin.PostAsync($"/Admin/Users/Details/{target.Id}?handler=Deactivate", siteAdminPage);
        var self = await global.PostAsync($"/Admin/Users/Details/{globalAdminId}?handler=Deactivate", ownPage);

        Assert.Equal(HttpStatusCode.Forbidden, byAdmin.Status);
        Assert.Equal(HttpStatusCode.Redirect, self.Status); // refused with a message
        Assert.True(await IsActiveAsync(target.Id));
        Assert.True(await IsActiveAsync(globalAdminId));
        Assert.DoesNotContain("data-testid=\"user-deactivate\"", ownPage, StringComparison.Ordinal);
    }

    // ---- AD group mappings ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task SiteGroupMapping_GrantsMembersTheRole_UntilRemoved()
    {
        var alpha = await SiteIdAsync("ALPHA");
        using var admin = new PageClient(factory, SiteAdminAlpha);
        using var member = new PageClient(factory, "DOMAIN\\test.user2"); // member of OB-Alpha-Facilities in the fake directory
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/Admin")).Status);
        var page = await admin.GetPageAsync($"/Admin/Sites/{alpha}/Access");
        Guid? mappingId = null;
        try
        {
            var added = await admin.PostAsync($"/Admin/Sites/{alpha}/Access?handler=AddGroup", page,
                ("AddGroup.GroupName", "domain\\ob-alpha-facilities"), ("AddGroup.Role", nameof(AppRole.PowerUser)));

            Assert.Equal(HttpStatusCode.Redirect, added.Status);
            mappingId = (await MappingsAsync("OB-ALPHA-FACILITIES")).Single().Id;
            var audit = (await AuditAsync(nameof(RoleGroupMapping), mappingId.Value)).Single();
            Assert.Equal(AuditActions.Created, audit.Action);
            Assert.Equal(alpha, audit.SiteId);

            Assert.Equal(AppRole.PowerUser, (await MappingsAsync("OB-ALPHA-FACILITIES")).Single().Role);
            Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/Admin")).Status);
            Assert.Equal(HttpStatusCode.OK, (await member.GetAsync($"/Admin/Bookings?site={alpha}")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync($"/Admin/Sites/Details/{alpha}")).Status);

            var removed = await admin.PostAsync($"/Admin/Sites/{alpha}/Access?handler=RemoveGroup&mappingId={mappingId}", page);
            Assert.Equal(HttpStatusCode.Redirect, removed.Status);
            Assert.Empty(await MappingsAsync("OB-ALPHA-FACILITIES"));
            Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/Admin")).Status);
        }
        finally
        {
            await DeleteMappingsAsync("OB-ALPHA-FACILITIES");
        }
    }

    [Fact]
    public async Task SiteGroupMapping_UnknownGroupIsRejected_OtherSitesAreForbidden()
    {
        var (siteId, _) = await NewSiteWithAsync(AppRole.SiteAdmin);
        using var admin = new PageClient(factory, SiteAdminAlpha);
        var page = await admin.GetPageAsync($"/Admin/Sites/{await SiteIdAsync("ALPHA")}/Access");

        var unknown = await admin.PostAsync($"/Admin/Sites/{await SiteIdAsync("ALPHA")}/Access?handler=AddGroup", page,
            ("AddGroup.GroupName", "OB-Does-Not-Exist"), ("AddGroup.Role", nameof(AppRole.SiteAdmin)));
        var foreign = await admin.PostAsync($"/Admin/Sites/{siteId}/Access?handler=AddGroup", page,
            ("AddGroup.GroupName", FakeGroups.AlphaAdmins), ("AddGroup.Role", nameof(AppRole.SiteAdmin)));

        Assert.Equal(HttpStatusCode.OK, unknown.Status);
        Assert.Contains("was found in Active Directory", unknown.Html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.Status);
        Assert.Empty(await MappingsAsync("OB-DOES-NOT-EXIST"));
        Assert.Empty(await MappingsAsync(FakeGroups.AlphaAdmins.ToUpperInvariant()));
    }

    [Fact]
    public async Task GlobalGroupMapping_GlobalAdminAddsAndRemoves_SiteAdminIsForbidden()
    {
        using var siteAdmin = new PageClient(factory, SiteAdminAlpha);
        using var global = new PageClient(factory, GlobalAdmin);
        var page = await global.GetPageAsync("/Admin/Users/GlobalAdmins");
        var siteAdminTokenPage = await siteAdmin.GetPageAsync($"/Admin/Sites/{await SiteIdAsync("ALPHA")}/Access");
        try
        {
            var denied = await siteAdmin.PostAsync("/Admin/Users/GlobalAdmins?handler=AddGroup", siteAdminTokenPage, ("AddGroup.GroupName", FakeGroups.AlphaAdmins));
            var added = await global.PostAsync("/Admin/Users/GlobalAdmins?handler=AddGroup", page, ("AddGroup.GroupName", FakeGroups.AlphaAdmins));
            var duplicateOfConfig = await global.PostAsync("/Admin/Users/GlobalAdmins?handler=AddGroup", page,
                ("AddGroup.GroupName", PostgresWebApplicationFactory.GlobalAdminGroup));

            Assert.Equal(HttpStatusCode.Forbidden, denied.Status);
            Assert.Equal(HttpStatusCode.Redirect, added.Status);
            Assert.Contains("server configuration", duplicateOfConfig.Html, StringComparison.Ordinal);
            var mapping = (await MappingsAsync(FakeGroups.AlphaAdmins.ToUpperInvariant())).Single();
            Assert.Equal(AppRole.GlobalAdmin, mapping.Role);
            Assert.Null(mapping.SiteId);

            var listed = await global.GetPageAsync("/Admin/Users/GlobalAdmins");
            Assert.Contains("data-testid=\"gui-group-row\"", listed, StringComparison.Ordinal);

            var removed = await global.PostAsync($"/Admin/Users/GlobalAdmins?handler=RemoveGroup&mappingId={mapping.Id}", page);
            Assert.Equal(HttpStatusCode.Redirect, removed.Status);
            Assert.Empty(await MappingsAsync(FakeGroups.AlphaAdmins.ToUpperInvariant()));
            Assert.Equal(AuditActions.Deleted, (await AuditAsync(nameof(RoleGroupMapping), mapping.Id)).Last().Action);
        }
        finally
        {
            await DeleteMappingsAsync(FakeGroups.AlphaAdmins.ToUpperInvariant());
        }
    }

    [Fact]
    public async Task GlobalGroupMapping_MakesMembersGlobalAdmin()
    {
        var directory = new StubDirectoryService();
        using var host = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Database:MigrateAtStartup", "false");
            b.UseSetting("Database:SeedDevData", "false");
            b.UseSetting("Authorization:GlobalAdminGroups:0", ""); // only the GUI group counts
            b.UseTestWindowsAuthentication();
            b.ConfigureTestServices(s => s.AddSingleton<IDirectoryService>(directory));
        });
        var sid = $"S-1-5-21-1-2-3-{Random.Shared.Next(100_000, 999_999_999)}";
        var name = $"DOMAIN\\test.{TestData.UniqueSuffix().ToLowerInvariant()}";
        directory.SetGroups(sid, "OB-GUI-GLOBAL-TEST");
        try
        {
            using var before = host.CreateClient();
            before.SignInAs(sid, name);
            Assert.Equal(HttpStatusCode.Forbidden, (await before.GetAsync(new Uri("/Admin", UriKind.Relative))).StatusCode);

            var (scope, db) = factory.CreateDbContext();
            await using (scope)
            {
                db.RoleGroupMappings.Add(RoleGroupMapping.ForGlobalAdmin("OB-GUI-Global-Test"));
                await db.SaveChangesAsync();
            }

            host.Services.GetRequiredService<IUserAccessCache>().InvalidateAll();
            using var after = host.CreateClient();
            after.SignInAs(sid, name);
            Assert.Equal(HttpStatusCode.OK, (await after.GetAsync(new Uri("/Admin/Settings", UriKind.Relative))).StatusCode);
        }
        finally
        {
            await DeleteMappingsAsync("OB-GUI-GLOBAL-TEST");
        }
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    /// <summary>Start of the main content of a re-rendered form page (assertion message).</summary>
    private static string FormErrors(string html)
    {
        var start = html.IndexOf("<main", StringComparison.Ordinal);
        return start < 0 ? html : html[start..Math.Min(html.Length, start + 6000)];
    }

    private static int CountOf(string html, string marker)
    {
        var count = 0;
        for (var i = html.IndexOf(marker, StringComparison.Ordinal); i >= 0; i = html.IndexOf(marker, i + marker.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private async Task<(Guid Id, string Username)> NewUserAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = TestData.AddUser(db);
        await db.SaveChangesAsync();
        return (user.Id, user.DomainUsername);
    }

    /// <summary>A new site and a new user with <paramref name="role"/> on it.</summary>
    private async Task<(Guid SiteId, string Username)> NewSiteWithAsync(AppRole role)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, _) = TestData.AddSiteWithDesks(db, deskCount: 0);
        var user = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteRole(user.Id, role, site.Id));
        await db.SaveChangesAsync();
        return (site.Id, user.DomainUsername);
    }

    private async Task GrantAsync(Guid userId, AppRole role, Guid siteId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteRole(userId, role, siteId));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> SiteIdAsync(string code)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.Sites.Where(s => s.Code == code).Select(s => s.Id).SingleAsync();
    }

    private async Task<Guid> UserIdAsync(string username)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var normalized = Domain.Users.User.NormalizeUsername(username);
        return await db.Users.Where(u => u.NormalizedDomainUsername == normalized).Select(u => u.Id).SingleAsync();
    }

    private async Task<UserRoleAssignment?> FindAssignmentAsync(Guid userId, Guid siteId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.UserRoleAssignments.AsNoTracking().SingleOrDefaultAsync(a => a.UserId == userId && a.SiteId == siteId);
    }

    private async Task<UserRoleAssignment> SingleAssignmentAsync(Guid userId, Guid siteId) =>
        await FindAssignmentAsync(userId, siteId) ?? throw new InvalidOperationException("assignment missing");

    private async Task<bool> IsAssignedGlobalAdminAsync(Guid userId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.UserRoleAssignments.AnyAsync(a => a.UserId == userId && a.Role == AppRole.GlobalAdmin);
    }

    private async Task<bool> IsActiveAsync(Guid userId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.Users.Where(u => u.Id == userId).Select(u => u.IsActive).SingleAsync();
    }

    private async Task<List<AuditEntry>> AuditAsync(string entityType, Guid entityId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var id = entityId.ToString();
        return await db.AuditEntries.AsNoTracking().Where(a => a.EntityType == entityType && a.EntityId == id).OrderBy(a => a.Id).ToListAsync();
    }

    private async Task<List<RoleGroupMapping>> MappingsAsync(string normalizedGroupName)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.RoleGroupMappings.AsNoTracking().Where(m => m.NormalizedGroupName == normalizedGroupName).ToListAsync();
    }

    /// <summary>Cleanup so other tests (e.g. "no groups configured → no directory lookup") see no mappings.</summary>
    private async Task DeleteMappingsAsync(string normalizedGroupName)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.RoleGroupMappings.RemoveRange(await db.RoleGroupMappings.Where(m => m.NormalizedGroupName == normalizedGroupName).ToListAsync());
        await db.SaveChangesAsync();
        factory.Services.GetRequiredService<IUserAccessCache>().InvalidateAll();
    }

    /// <summary>Groups of the fake directory (Infrastructure's list is internal).</summary>
    private static class FakeGroups
    {
        public const string AlphaAdmins = "OB-Alpha-Admins";
    }
}
