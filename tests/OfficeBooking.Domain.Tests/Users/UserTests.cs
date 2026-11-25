using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Domain.Tests.Users;

public class UserTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 10, 6, 0, 0, TimeSpan.Zero);
    private const string Sid = "S-1-5-21-1000-2000-3000-1001";

    [Fact]
    public void Create_SetsDirectoryAttributes()
    {
        var user = User.Create(Sid, @"DOMAIN\jdoe", "Jane Doe", "jane.doe@company.example", "Site Alpha", Now);

        Assert.Equal(Sid, user.ObjectSid);
        Assert.Equal(@"DOMAIN\jdoe", user.DomainUsername);
        Assert.Equal("Jane Doe", user.DisplayName);
        Assert.Equal("jane.doe@company.example", user.Email);
        Assert.Equal(Now, user.LastSeenAt);
        Assert.Equal(Now, user.DirectorySyncedAt);
        Assert.True(user.IsActive);
    }

    [Fact]
    public void Create_SetsNormalizedUsername_AndRenameUpdatesIt()
    {
        var user = User.Create(Sid, @"DOMAIN\jdoe", "Jane Doe", null, null, Now);
        Assert.Equal(@"DOMAIN\JDOE", user.NormalizedDomainUsername);

        user.UpdateFromDirectory(@"Domain\Jane.Smith", "Jane Smith", null, null, Now);

        Assert.Equal(@"DOMAIN\JANE.SMITH", user.NormalizedDomainUsername);
        Assert.Equal(User.NormalizeUsername(@" domain\jane.smith "), user.NormalizedDomainUsername);
    }

    [Fact]
    public void Create_MissingDisplayName_FallsBackToUsername()
    {
        var user = User.Create(Sid, @"DOMAIN\jdoe", null, null, null, Now);

        Assert.Equal(@"DOMAIN\jdoe", user.DisplayName);
        Assert.Null(user.Email);
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"DOMAIN\jdoe")]
    public void Create_InvalidSid_Throws(string sid)
    {
        Assert.Throws<DomainValidationException>(() => User.Create(sid, @"DOMAIN\jdoe", null, null, null, Now));
    }

    [Fact]
    public void UpdateFromDirectory_HandlesRename()
    {
        var user = User.Create(Sid, @"DOMAIN\jdoe", "Jane Doe", null, null, Now);

        user.UpdateFromDirectory(@"DOMAIN\jsmith", "Jane Smith", null, null, Now.AddHours(1));

        Assert.Equal(Sid, user.ObjectSid);
        Assert.Equal(@"DOMAIN\jsmith", user.DomainUsername);
        Assert.Equal(Now.AddHours(1), user.DirectorySyncedAt);
    }

    [Fact]
    public void SetHomeSite_EmptyGuid_Throws()
    {
        var user = User.Create(Sid, @"DOMAIN\jdoe", null, null, null, Now);

        Assert.Throws<DomainValidationException>(() => user.SetHomeSite(Guid.Empty));
        user.SetHomeSite(null);
        Assert.Null(user.HomeSiteId);
    }

    [Fact]
    public void RoleAssignments_ScopeMatchesRole()
    {
        var userId = Guid.NewGuid();
        var siteId = Guid.NewGuid();

        var siteAdmin = UserRoleAssignment.GrantSiteAdmin(userId, siteId);
        var globalAdmin = UserRoleAssignment.GrantGlobalAdmin(userId);

        Assert.Equal(AppRole.SiteAdmin, siteAdmin.Role);
        Assert.Equal(siteId, siteAdmin.SiteId);
        Assert.Equal(AppRole.GlobalAdmin, globalAdmin.Role);
        Assert.Null(globalAdmin.SiteId);
        Assert.Throws<DomainValidationException>(() => UserRoleAssignment.GrantSiteAdmin(userId, Guid.Empty));
    }
}
