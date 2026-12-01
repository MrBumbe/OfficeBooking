using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Application.Tests.Security;

/// <summary>Group Manager rules of <see cref="IAccessScope"/> (T27, ADR-053).</summary>
public class TeamAccessRulesTests
{
    private static readonly Guid Alpha = Guid.CreateVersion7();
    private static readonly Guid Beta = Guid.CreateVersion7();
    private static readonly Guid Me = Guid.CreateVersion7();
    private static readonly Guid Member = Guid.CreateVersion7();
    private static readonly Guid Outsider = Guid.CreateVersion7();

    [Fact]
    public void GroupManager_ManagesOnlyTeamMembers_OnTheTeamsSite()
    {
        var scope = GroupManager();

        Assert.True(scope.IsAnyAdmin());
        Assert.True(scope.IsGroupManager(Alpha));
        Assert.False(scope.IsGroupManager(Beta));
        Assert.True(scope.CanManageBookingsOf(Alpha, Member));
        Assert.False(scope.CanManageBookingsOf(Alpha, Outsider));
        Assert.False(scope.CanManageBookingsOf(Beta, Member)); // the team belongs to Alpha
        Assert.False(scope.CanManageBookings(Alpha)); // not the whole site
        Assert.False(scope.CanManageTeams(Alpha));
    }

    [Fact]
    public void GroupManager_BooksForMembers_AndAsGuestHost_NotForOthers()
    {
        var scope = GroupManager();

        Assert.True(scope.CanBookForOthers(Alpha));
        Assert.False(scope.CanBookForOthers(Beta));
        Assert.True(scope.CanBookFor(Alpha, Me, Member));
        Assert.True(scope.CanBookFor(Alpha, Me, Me)); // a guest hosted by the Group Manager
        Assert.False(scope.CanBookFor(Alpha, Me, Outsider));
        Assert.False(scope.CanBookFor(Beta, Me, Me));
    }

    [Fact]
    public void GroupManager_ReachesTheTeamsSite_WithoutAGrant()
    {
        var scope = GroupManager();

        Assert.True(scope.CanBookOnSite(Alpha, new DateOnly(2031, 1, 1)));
        Assert.False(scope.CanBookOnSite(Beta, new DateOnly(2031, 1, 1)));
    }

    [Fact]
    public void BookingRole_IsManagerForTeamMembersBookings_OwnBookingsStayOwnerBookings()
    {
        var scope = GroupManager(includeSelf: true);

        Assert.Equal(BookingActorRole.Manager, BookingAccess.RoleFor(scope, Me, Member, Alpha));
        Assert.Equal(BookingActorRole.Owner, BookingAccess.RoleFor(scope, Me, Me, Alpha)); // cutoff still applies to their own
        Assert.Equal(BookingActorRole.None, BookingAccess.RoleFor(scope, Me, Outsider, Alpha));
        Assert.Equal(BookingActorRole.None, BookingAccess.RoleFor(scope, Me, Member, Beta));
    }

    [Fact]
    public void Names_OnAHidingSite_AreVisibleForTeamMembersOnly()
    {
        var scope = GroupManager();

        Assert.True(BookedByVisibility.CanSeeName(scope, Alpha, siteShowsBookedBy: false, Member));
        Assert.False(BookedByVisibility.CanSeeName(scope, Alpha, siteShowsBookedBy: false, Outsider));
        Assert.True(BookedByVisibility.CanSeeName(scope, Alpha, siteShowsBookedBy: true, Outsider));
        Assert.True(BookedByVisibility.ShowsHost(scope, Alpha, Member));
        Assert.False(BookedByVisibility.ShowsHost(scope, Alpha, Outsider));
    }

    [Fact]
    public void TeamManagement_IsForSiteManagersSiteAdminsAndGlobalAdmins_NotPowerUsers()
    {
        Assert.True(new Scope(managed: [Alpha]).CanManageTeams(Alpha));
        Assert.True(new Scope(administered: [Alpha]).CanManageTeams(Alpha));
        Assert.True(new Scope(globalAdmin: true).CanManageTeams(Beta));
        Assert.False(new Scope(powerUser: [Alpha]).CanManageTeams(Alpha));
        Assert.False(new Scope(managed: [Alpha]).CanManageTeams(Beta));
    }

    [Fact]
    public void SiteRoles_StillManageEveryonesBookings_WhenAlsoGroupManager()
    {
        var scope = new Scope(powerUser: [Alpha], teams: new() { [Alpha] = [Member] });

        Assert.True(scope.CanManageBookingsOf(Alpha, Outsider));
        Assert.True(scope.CanBookFor(Alpha, Me, Outsider));
        Assert.Equal(BookingActorRole.Manager, BookingAccess.RoleFor(scope, Me, Outsider, Alpha));
    }

    private static Scope GroupManager(bool includeSelf = false) =>
        new(teams: new() { [Alpha] = includeSelf ? [Member, Me] : [Member] });

    private sealed class Scope(
        bool globalAdmin = false,
        Guid[]? administered = null,
        Guid[]? managed = null,
        Guid[]? powerUser = null,
        Dictionary<Guid, Guid[]>? teams = null) : IAccessScope
    {
        public bool IsGlobalAdmin { get; } = globalAdmin;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = (administered ?? []).ToHashSet();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = (managed ?? []).ToHashSet();

        public IReadOnlySet<Guid> PowerUserSiteIds { get; } = (powerUser ?? []).ToHashSet();

        public IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> TeamMemberIds { get; } =
            (teams ?? []).ToDictionary(t => t.Key, t => (IReadOnlySet<Guid>)t.Value.ToHashSet());
    }
}
