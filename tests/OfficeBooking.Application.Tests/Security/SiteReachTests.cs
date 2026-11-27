using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Tests.Security;

/// <summary>Site access for booking (T17k): merging grants and the "may book on this day" rule.</summary>
public class SiteReachTests
{
    private static readonly Guid Alpha = Guid.CreateVersion7();
    private static readonly Guid Beta = Guid.CreateVersion7();
    private static readonly DateOnly Dec5 = new(2026, 12, 5);
    private static readonly DateOnly Dec9 = new(2026, 12, 9);

    [Fact]
    public void MergeGrants_UntilFurtherNoticeWins_OtherwiseTheLatestLastDay()
    {
        var merged = UserAccess.MergeGrants([(Alpha, Dec5), (Alpha, Dec9), (Beta, Dec9), (Beta, null), (Beta, Dec5)]);

        Assert.Equal(Dec9, merged[Alpha]);
        Assert.Null(merged[Beta]);
    }

    [Fact]
    public void CanBookOnSite_NeedsAGrantCoveringTheDay_OrAManagingRole()
    {
        var user = new Scope(grants: new Dictionary<Guid, DateOnly?> { [Alpha] = Dec5 });
        var manager = new Scope(managed: [Beta]);
        var global = new Scope(globalAdmin: true);

        Assert.True(user.CanBookOnSite(Alpha, Dec5));
        Assert.False(user.CanBookOnSite(Alpha, Dec5.AddDays(1)));
        Assert.False(user.CanBookOnSite(Beta, Dec5));        // closed by default
        Assert.True(manager.CanBookOnSite(Beta, Dec9));
        Assert.False(manager.CanBookOnSite(Alpha, Dec5));
        Assert.True(global.CanBookOnSite(Alpha, Dec9));
    }

    [Fact]
    public void AccessEndedViolation_NamesTheLastDay()
    {
        var user = new Scope(grants: new Dictionary<Guid, DateOnly?> { [Alpha] = Dec5 });

        Assert.Null(SiteReach.AccessEndedViolation(user, Alpha, Dec5));
        var ended = SiteReach.AccessEndedViolation(user, Alpha, Dec9);
        Assert.Equal(PolicyViolationCode.AccessEnded, ended!.Code);
        Assert.Contains("2026-12-05", ended.Message, StringComparison.Ordinal);
        Assert.Equal("You do not have access to book on this site.", SiteReach.AccessEndedViolation(user, Beta, Dec5)!.Message);
    }

    [Fact]
    public void Today_IsTheSitesLocalDate()
    {
        var lateUtc = new DateTimeOffset(2026, 12, 5, 23, 30, 0, TimeSpan.Zero);

        Assert.Equal(new DateOnly(2026, 12, 6), SiteReach.Today("Europe/Stockholm", lateUtc));
        Assert.Equal(new DateOnly(2026, 12, 5), SiteReach.Today("America/New_York", lateUtc));
    }

    private sealed class Scope(
        bool globalAdmin = false,
        Guid[]? managed = null,
        IReadOnlyDictionary<Guid, DateOnly?>? grants = null) : IAccessScope
    {
        public bool IsGlobalAdmin { get; } = globalAdmin;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = new HashSet<Guid>();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = (managed ?? []).ToHashSet();

        public IReadOnlyDictionary<Guid, DateOnly?> BookingSites { get; } = grants ?? new Dictionary<Guid, DateOnly?>();
    }
}
