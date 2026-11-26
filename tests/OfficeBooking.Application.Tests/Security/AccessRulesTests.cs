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
    public void SiteManager_ManagesLocationsOfAssignedSites_ButDoesNotAdministerThem()
    {
        var scope = new Scope(false, [], [Beta]);

        Assert.True(scope.IsAnyAdmin());
        Assert.False(scope.IsSiteOrGlobalAdmin());
        Assert.True(scope.CanManageSite(Beta));
        Assert.False(scope.CanManageSite(Alpha));
        Assert.False(scope.CanAdministerSite(Beta));
        Assert.Empty(Sites().WhereAdministrable(scope, s => s.SiteId));
        Assert.All(Sites().WhereManageable(scope, s => s.SiteId), s => Assert.Equal(Beta, s.SiteId));
    }

    [Fact]
    public void SiteAdmin_ManagesOwnSites_AndManagedSitesAreAdded()
    {
        var scope = new Scope(false, [Alpha], [Beta]);

        Assert.True(scope.IsSiteOrGlobalAdmin());
        Assert.True(scope.CanManageSite(Alpha));
        Assert.Equal(3, Sites().WhereManageable(scope, s => s.SiteId).Count());
        Assert.Equal(2, Sites().WhereAdministrable(scope, s => s.SiteId).Count());
    }

    [Fact]
    public void GlobalAdmin_ManagesEverySite()
    {
        var scope = new Scope(true);

        Assert.True(scope.CanManageSite(Beta));
        Assert.Equal(3, Sites().WhereManageable(scope, s => s.SiteId).Count());
    }

    [Theory]
    [InlineData("OB-Admins", "OB-ADMINS")]
    [InlineData(" DOMAIN\\ob-admins ", "OB-ADMINS")]
    [InlineData("ob-admins", "OB-ADMINS")]
    public void GroupNames_AreNormalizedWithoutDomain(string input, string expected) =>
        Assert.Equal(expected, OfficeBooking.Domain.Users.RoleGroupMapping.NormalizeGroupName(input));

    private static IQueryable<(Guid SiteId, string Name)> Sites() =>
        new[] { (Alpha, "a1"), (Alpha, "a2"), (Beta, "b1") }.AsQueryable();

    private sealed class Scope(bool isGlobalAdmin, Guid[] siteIds, Guid[] managedSiteIds) : IAccessScope
    {
        public Scope(bool isGlobalAdmin, params Guid[] siteIds)
            : this(isGlobalAdmin, siteIds, [])
        {
        }

        public bool IsGlobalAdmin { get; } = isGlobalAdmin;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = siteIds.ToHashSet();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = managedSiteIds.ToHashSet();
    }
}
