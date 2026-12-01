using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Users;

namespace OfficeBooking.Application.Tests.Security;

public class AccessRulesTests
{
    private static readonly Guid Alpha = Guid.CreateVersion7();
    private static readonly Guid Beta = Guid.CreateVersion7();

    [Theory]
    [InlineData("OB-GlobalAdmins", true)]
    [InlineData("ob-globaladmins", true)]
    [InlineData("DOMAIN\\OB-GlobalAdmins", true)]
    [InlineData(" OB-GlobalAdmins ", true)]
    [InlineData("OB-GlobalAdmins-Old", false)]
    [InlineData("", false)]
    public void GroupMatch_IsCaseInsensitiveAndIgnoresDomainPrefix(string configured, bool expected) =>
        Assert.Equal(expected, UserAccessResolver.IsMemberOfAny(["Domain Users", "OB-GlobalAdmins"], [configured]));

    [Fact]
    public void GroupMatch_WithoutConfiguredGroups_IsFalse() =>
        Assert.False(UserAccessResolver.IsMemberOfAny(["OB-GlobalAdmins"], []));

    [Theory]
    [InlineData("DOMAIN\\jdoe", true)]
    [InlineData("domain\\JDOE", true)]
    [InlineData("OTHER\\jdoe", false)]
    [InlineData("jdoe", false)]
    public void BootstrapList_MatchesFullUsernameCaseInsensitively(string signedIn, bool expected) =>
        Assert.Equal(expected, UserAccessResolver.IsListed(signedIn, ["", "DOMAIN\\jdoe"]));

    [Fact]
    public void GlobalAdmin_CanAdministerEverySite()
    {
        var scope = new Scope(true);

        Assert.True(scope.IsAnyAdmin());
        Assert.True(scope.CanAdministerSite(Beta));
        Assert.Equal(3, Sites().WhereAdministrable(scope, s => s.SiteId).Count());
    }

    [Fact]
    public void SiteAdmin_IsLimitedToAssignedSites()
    {
        var scope = new Scope(false, Alpha);

        Assert.True(scope.IsAnyAdmin());
        Assert.True(scope.CanAdministerSite(Alpha));
        Assert.False(scope.CanAdministerSite(Beta));
        Assert.All(Sites().WhereAdministrable(scope, s => s.SiteId), s => Assert.Equal(Alpha, s.SiteId));
    }

    [Fact]
    public void RegularUser_HasNoAdminScope()
    {
        var scope = new Scope(false);

        Assert.False(scope.IsAnyAdmin());
        Assert.False(scope.CanAdministerSite(Alpha));
        Assert.Empty(Sites().WhereAdministrable(scope, s => s.SiteId));
    }

    [Fact]
    public void SiteManager_ManagesBookingsOfAssignedSites_ButNotLocationsOrAdministration()
    {
        var scope = new Scope(false, [], [Beta]);

        Assert.True(scope.IsAnyAdmin());
        Assert.False(scope.IsSiteOrGlobalAdmin());
        Assert.True(scope.CanManageBookings(Beta));
        Assert.False(scope.CanManageBookings(Alpha));
        Assert.False(scope.CanAdministerLocations(Beta));
        Assert.False(scope.CanAdministerSite(Beta));
        Assert.True(scope.CanBookOnSite(Beta, new DateOnly(2030, 1, 1)));
        Assert.Empty(Sites().WhereAdministrable(scope, s => s.SiteId));
        Assert.All(Sites().WhereBookingsManageable(scope, s => s.SiteId), s => Assert.Equal(Beta, s.SiteId));
    }

    [Fact]
    public void PowerUser_ManagesBookingsOfAssignedSites_ButNotLocationsOrAdministration()
    {
        var scope = new Scope(false, [], [], [Alpha]);

        Assert.True(scope.IsAnyAdmin());
        Assert.False(scope.IsSiteOrGlobalAdmin());
        Assert.True(scope.CanManageBookings(Alpha));
        Assert.False(scope.CanManageBookings(Beta));
        Assert.False(scope.CanAdministerLocations(Alpha));
        Assert.False(scope.CanAdministerSite(Alpha));
        Assert.True(scope.CanBookOnSite(Alpha, new DateOnly(2030, 1, 1)));
        Assert.False(scope.CanBookOnSite(Beta, new DateOnly(2030, 1, 1)));
        Assert.Empty(Sites().WhereAdministrable(scope, s => s.SiteId));
        Assert.Equal(2, Sites().WhereBookingsManageable(scope, s => s.SiteId).Count());
    }

    [Fact]
    public void SiteAdmin_AdministersLocationsOfOwnSites_AndBookingSitesAreAdded()
    {
        var scope = new Scope(false, [Alpha], [Beta]);

        Assert.True(scope.IsSiteOrGlobalAdmin());
        Assert.True(scope.CanManageBookings(Alpha));
        Assert.True(scope.CanAdministerLocations(Alpha));
        Assert.False(scope.CanAdministerLocations(Beta));
        Assert.Equal(3, Sites().WhereBookingsManageable(scope, s => s.SiteId).Count());
        Assert.Equal(2, Sites().WhereAdministrable(scope, s => s.SiteId).Count());
    }

    [Fact]
    public void GlobalAdmin_ManagesEverySite()
    {
        var scope = new Scope(true);

        Assert.True(scope.CanManageBookings(Beta));
        Assert.True(scope.CanAdministerLocations(Beta));
        Assert.Equal(3, Sites().WhereBookingsManageable(scope, s => s.SiteId).Count());
    }

    [Theory]
    [InlineData("OB-Admins", "OB-ADMINS")]
    [InlineData(" DOMAIN\\ob-admins ", "OB-ADMINS")]
    [InlineData("ob-admins", "OB-ADMINS")]
    public void GroupNames_AreNormalizedWithoutDomain(string input, string expected) =>
        Assert.Equal(expected, OfficeBooking.Domain.Users.RoleGroupMapping.NormalizeGroupName(input));

    private static IQueryable<(Guid SiteId, string Name)> Sites() =>
        new[] { (Alpha, "a1"), (Alpha, "a2"), (Beta, "b1") }.AsQueryable();

    private sealed class Scope(bool isGlobalAdmin, Guid[] siteIds, Guid[] managedSiteIds, Guid[]? powerUserSiteIds = null) : IAccessScope
    {
        public Scope(bool isGlobalAdmin, params Guid[] siteIds)
            : this(isGlobalAdmin, siteIds, [])
        {
        }

        public IReadOnlySet<Guid> PowerUserSiteIds { get; } = (powerUserSiteIds ?? []).ToHashSet();

        public bool IsGlobalAdmin { get; } = isGlobalAdmin;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = siteIds.ToHashSet();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = managedSiteIds.ToHashSet();
    }
}
