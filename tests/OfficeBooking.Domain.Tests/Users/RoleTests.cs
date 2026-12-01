using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Domain.Tests.Users;

public class RoleTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid SiteId = Guid.CreateVersion7();

    [Theory]
    [InlineData(AppRole.SiteAdmin)]
    [InlineData(AppRole.SiteManager)]
    [InlineData(AppRole.PowerUser)]
    public void SiteRole_IsScopedToTheSite(AppRole role)
    {
        var assignment = UserRoleAssignment.GrantSiteRole(UserId, role, SiteId);

        Assert.Equal(role, assignment.Role);
        Assert.Equal(SiteId, assignment.SiteId);
        Assert.True(role.IsSiteRole());
        Assert.Equal(role, RoleGroupMapping.ForSite("OB-Group", role, SiteId).Role);
    }

    [Fact]
    public void GrantPowerUser_IsASiteRole() =>
        Assert.Equal(AppRole.PowerUser, UserRoleAssignment.GrantPowerUser(UserId, SiteId).Role);

    [Fact]
    public void GlobalAdmin_IsNotASiteRole()
    {
        Assert.False(AppRole.GlobalAdmin.IsSiteRole());
        Assert.Throws<DomainValidationException>(() => UserRoleAssignment.GrantSiteRole(UserId, AppRole.GlobalAdmin, SiteId));
        Assert.Throws<DomainValidationException>(() => RoleGroupMapping.ForSite("OB-Admins", AppRole.GlobalAdmin, SiteId));
    }

    [Fact]
    public void SiteRole_RequiresSite() =>
        Assert.Throws<DomainValidationException>(() => UserRoleAssignment.GrantSiteManager(UserId, Guid.Empty));

    [Fact]
    public void GroupMapping_KeepsNameAsEnteredAndNormalizesForMatching()
    {
        var mapping = RoleGroupMapping.ForSite(" DOMAIN\\OB-Alpha-Facilities ", AppRole.SiteManager, SiteId);

        Assert.Equal("DOMAIN\\OB-Alpha-Facilities", mapping.GroupName);
        Assert.Equal("OB-ALPHA-FACILITIES", mapping.NormalizedGroupName);
        Assert.Equal(SiteId, mapping.SiteId);
        Assert.Null(RoleGroupMapping.ForGlobalAdmin("OB-GlobalAdmins").SiteId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("DOMAIN\\")]
    [InlineData("\\group")]
    [InlineData("A\\B\\C")]
    [InlineData("group*")]
    [InlineData("a,b")]
    [InlineData("user@company.example")]
    public void GroupMapping_RejectsInvalidNames(string name) =>
        Assert.Throws<DomainValidationException>(() => RoleGroupMapping.ForGlobalAdmin(name));

    [Fact]
    public void GroupMapping_RejectsTooLongNames() =>
        Assert.Throws<DomainValidationException>(() => RoleGroupMapping.ForGlobalAdmin(new string('g', RoleGroupMapping.GroupNameMaxLength + 1)));

    [Fact]
    public void User_AuditsOnlyActivation()
    {
        var user = User.Create("S-1-5-21-1-2-3-4", "DOMAIN\\jdoe", "Jane Doe", null, null, DateTimeOffset.UnixEpoch);

        Assert.True(user.IsAuditedProperty(nameof(User.IsActive)));
        Assert.True(user.IsAuditedProperty(nameof(User.DeactivatedAt)));
        Assert.False(user.IsAuditedProperty(nameof(User.LastSeenAt)));
        Assert.False(user.IsAuditedProperty(nameof(User.DisplayName)));
    }
}
