using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Domain.Tests.Users;

public class SiteAccessGrantTests
{
    private static readonly Guid SiteId = Guid.CreateVersion7();
    private static readonly Guid UserId = Guid.CreateVersion7();

    [Fact]
    public void UserGrant_UntilFurtherNotice_CoversEveryDay()
    {
        var grant = SiteAccessGrant.ForUser(SiteId, UserId);

        Assert.False(grant.IsGroupGrant);
        Assert.Equal(UserId, grant.UserId);
        Assert.Null(grant.GroupName);
        Assert.True(grant.CoversDay(new DateOnly(2099, 12, 31)));
    }

    [Fact]
    public void LastDay_IsInclusive()
    {
        var grant = SiteAccessGrant.ForUser(SiteId, UserId, new DateOnly(2026, 12, 5));

        Assert.True(grant.CoversDay(new DateOnly(2026, 12, 5)));
        Assert.False(grant.CoversDay(new DateOnly(2026, 12, 6)));

        grant.SetLastDay(null);
        Assert.True(grant.CoversDay(new DateOnly(2026, 12, 6)));
    }

    [Fact]
    public void GroupGrant_KeepsTheNameAsEntered_AndNormalizesIt()
    {
        var grant = SiteAccessGrant.ForGroup(SiteId, " DOMAIN\\ob-alpha-staff ");

        Assert.True(grant.IsGroupGrant);
        Assert.Null(grant.UserId);
        Assert.Equal("DOMAIN\\ob-alpha-staff", grant.GroupName);
        Assert.Equal("OB-ALPHA-STAFF", grant.NormalizedGroupName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad/name")]
    [InlineData("a\\b\\c")]
    public void GroupGrant_WithAnInvalidName_IsRejected(string name) =>
        Assert.Throws<DomainValidationException>(() => SiteAccessGrant.ForGroup(SiteId, name));

    [Fact]
    public void EmptyIds_AreRejected()
    {
        Assert.Throws<DomainValidationException>(() => SiteAccessGrant.ForUser(Guid.Empty, UserId));
        Assert.Throws<DomainValidationException>(() => SiteAccessGrant.ForUser(SiteId, Guid.Empty));
        Assert.Throws<DomainValidationException>(() => SiteAccessGrant.ForGroup(Guid.Empty, "OB-Staff"));
    }
}
