using System.Linq.Expressions;

namespace OfficeBooking.Application.Common.Security;

/// <summary>
/// What the current user may administer. Every admin query is filtered through it
/// (<see cref="AccessScopeExtensions.WhereAdministrable{T}"/>); site ids used for authorization must come from the
/// database, never from the request (SECURITY.md §3).
/// </summary>
public interface IAccessScope
{
    /// <summary>Global Admin: every site, including sites created later.</summary>
    bool IsGlobalAdmin { get; }

    /// <summary>Sites the user administers as Site Admin (assignments or AD groups; empty for regular users).</summary>
    IReadOnlySet<Guid> AdministeredSiteIds { get; }

    /// <summary>
    /// Sites where the user is Site Manager only (ADR-032, ADR-053): the site's bookings, lists and dashboard – no
    /// locations, settings, policy or roles. Never contains a site of <see cref="AdministeredSiteIds"/>.
    /// </summary>
    IReadOnlySet<Guid> ManagedSiteIds { get; }

    /// <summary>
    /// Sites where the user is Power User only (ADR-053): the site's bookings, lists and dashboard. Never contains a
    /// site of <see cref="AdministeredSiteIds"/> or <see cref="ManagedSiteIds"/>.
    /// </summary>
    IReadOnlySet<Guid> PowerUserSiteIds => NoSites.Instance;

    /// <summary>
    /// Sites the user may see and book through access grants (T17k, ADR-046), with the last site-local day of the access
    /// (<c>null</c> = until further notice). Sites without a grant are closed – except to their administrators and managers
    /// (<see cref="AccessScopeExtensions.CanBookOnSite"/>).
    /// </summary>
    IReadOnlyDictionary<Guid, DateOnly?> BookingSites => NoBookingSites.Instance;

    /// <summary>
    /// Group Manager (T27, ADR-053): per site where the user owns at least one team, the members of those teams (users,
    /// and members of the teams' AD groups who signed in once). Resolved at sign-in and cached like the roles.
    /// </summary>
    IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> TeamMemberIds => NoTeams.Instance;
}

/// <summary>Shared empty team member map.</summary>
internal static class NoTeams
{
    public static readonly IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> Instance = new Dictionary<Guid, IReadOnlySet<Guid>>();
}

/// <summary>Shared empty site set.</summary>
internal static class NoSites
{
    public static readonly IReadOnlySet<Guid> Instance = new HashSet<Guid>();
}

/// <summary>Shared empty grant list.</summary>
internal static class NoBookingSites
{
    public static readonly IReadOnlyDictionary<Guid, DateOnly?> Instance = new Dictionary<Guid, DateOnly?>();
}

/// <summary>Checks and query filters based on an <see cref="IAccessScope"/>.</summary>
public static class AccessScopeExtensions
{
    /// <summary>
    /// Global Admin, or Site Admin / Site Manager / Power User / Group Manager of at least one site (may open the admin
    /// area).
    /// </summary>
    public static bool IsAnyAdmin(this IAccessScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsGlobalAdmin || scope.AdministeredSiteIds.Count > 0 || scope.ManagedSiteIds.Count > 0
               || scope.PowerUserSiteIds.Count > 0 || scope.TeamMemberIds.Count > 0;
    }

    /// <summary>
    /// Team management – create teams, pick their Group Managers and members (T27, ADR-053): Site Managers and Site Admins
    /// of the site and Global Admins (not Power Users).
    /// </summary>
    public static bool CanManageTeams(this IAccessScope scope, Guid siteId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.CanAdministerSite(siteId) || scope.ManagedSiteIds.Contains(siteId);
    }

    /// <summary>
    /// Attendance per person and team for the whole site (T28, ADR-053): Site Managers and Site Admins of the site and
    /// Global Admins – the same people as <see cref="CanManageTeams"/>. Group Managers see their own teams only; Power
    /// Users none.
    /// </summary>
    public static bool CanSeeSiteAttendance(this IAccessScope scope, Guid siteId) => scope.CanManageTeams(siteId);

    /// <summary>Group Manager of at least one team on the site (T27, ADR-053).</summary>
    public static bool IsGroupManager(this IAccessScope scope, Guid siteId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.TeamMemberIds.ContainsKey(siteId);
    }

    /// <summary>Whether <paramref name="userId"/> is in one of the teams the user manages on the site.</summary>
    public static bool IsTeamMember(this IAccessScope scope, Guid siteId, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.TeamMemberIds.TryGetValue(siteId, out var members) && members.Contains(userId);
    }

    /// <summary>
    /// Manage the bookings of one person on the site – book for them, cancel/move their bookings and the guest bookings
    /// they host, see their name (ADR-053): everyone with <see cref="CanManageBookings"/>, and a Group Manager for the
    /// members of their teams.
    /// </summary>
    public static bool CanManageBookingsOf(this IAccessScope scope, Guid siteId, Guid userId) =>
        scope.CanManageBookings(siteId) || scope.IsTeamMember(siteId, userId);

    /// <summary>
    /// May book for someone else or for a guest on the site at all (offers "Book for"): booking managers and Group
    /// Managers. Who may be picked is checked with <see cref="CanManageBookingsOf"/>.
    /// </summary>
    public static bool CanBookForOthers(this IAccessScope scope, Guid siteId) =>
        scope.CanManageBookings(siteId) || scope.IsGroupManager(siteId);

    /// <summary>
    /// May book on the site for <paramref name="userId"/> (a colleague, or the host of a guest booking):
    /// <see cref="CanManageBookingsOf"/>, or a Group Manager hosting a guest themselves.
    /// </summary>
    public static bool CanBookFor(this IAccessScope scope, Guid siteId, Guid actorUserId, Guid userId) =>
        scope.CanManageBookingsOf(siteId, userId) || (userId == actorUserId && scope.IsGroupManager(siteId));

    /// <summary>Global Admin or Site Admin of at least one site (may manage users and roles, booking policies).</summary>
    public static bool IsSiteOrGlobalAdmin(this IAccessScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsGlobalAdmin || scope.AdministeredSiteIds.Count > 0;
    }

    /// <summary>Full site administration: settings, booking policy, booking access, administrators and managers of the site.</summary>
    public static bool CanAdministerSite(this IAccessScope scope, Guid siteId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsGlobalAdmin || scope.AdministeredSiteIds.Contains(siteId);
    }

    /// <summary>
    /// Location administration – buildings, floors, areas, desks, floor plans, equipment tags (ADR-053): Site Admins of
    /// the site and Global Admins only.
    /// </summary>
    public static bool CanAdministerLocations(this IAccessScope scope, Guid siteId) => scope.CanAdministerSite(siteId);

    /// <summary>
    /// Booking management (ADR-053): book for anyone and for guests, always see who booked, cancel/move others'
    /// bookings, site bookings/people lists and the dashboard – Power Users, Site Managers and Site Admins of the site and
    /// Global Admins.
    /// </summary>
    public static bool CanManageBookings(this IAccessScope scope, Guid siteId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.CanAdministerSite(siteId) || scope.ManagedSiteIds.Contains(siteId) || scope.PowerUserSiteIds.Contains(siteId);
    }

    /// <summary>
    /// Whether the user may see the site and book on the site-local day <paramref name="day"/> (T17k, ADR-046): its
    /// administrators, managers, Power Users and Group Managers and Global Admins always; others through a grant that
    /// covers the day.
    /// For "may the user see the site now" pass the site's today.
    /// </summary>
    public static bool CanBookOnSite(this IAccessScope scope, Guid siteId, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.CanBookForOthers(siteId)
               || (scope.BookingSites.TryGetValue(siteId, out var lastDay) && (lastDay is null || day <= lastDay.Value));
    }

    /// <summary>
    /// Restricts <paramref name="query"/> to rows whose site (selected by <paramref name="siteId"/>) the user administers:
    /// unfiltered for Global Admins, nothing for non-admins. The site id list is sent as a query parameter.
    /// </summary>
    public static IQueryable<T> WhereAdministrable<T>(this IQueryable<T> query, IAccessScope scope, Expression<Func<T, Guid>> siteId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return WhereSiteIn(query, scope.IsGlobalAdmin, scope.AdministeredSiteIds, siteId);
    }

    /// <summary>
    /// Like <see cref="WhereAdministrable{T}"/>, but for booking management (<see cref="CanManageBookings"/>): also the
    /// sites where the user is Site Manager or Power User (ADR-053).
    /// </summary>
    public static IQueryable<T> WhereBookingsManageable<T>(this IQueryable<T> query, IAccessScope scope, Expression<Func<T, Guid>> siteId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return WhereSiteIn(query, scope.IsGlobalAdmin, scope.BookingManagedSiteIds(), siteId);
    }

    /// <summary>
    /// Like <see cref="WhereAdministrable{T}"/>, but for team management and site-wide attendance
    /// (<see cref="CanManageTeams"/>): also the sites where the user is Site Manager – not Power User.
    /// </summary>
    public static IQueryable<T> WhereTeamsManageable<T>(this IQueryable<T> query, IAccessScope scope, Expression<Func<T, Guid>> siteId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return WhereSiteIn(query, scope.IsGlobalAdmin, scope.AdministeredSiteIds.Union(scope.ManagedSiteIds).ToHashSet(), siteId);
    }

    /// <summary>Sites (besides "all" for Global Admins) where <see cref="CanManageBookings"/> holds.</summary>
    public static IReadOnlySet<Guid> BookingManagedSiteIds(this IAccessScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.AdministeredSiteIds.Union(scope.ManagedSiteIds).Union(scope.PowerUserSiteIds).ToHashSet();
    }

    private static IQueryable<T> WhereSiteIn<T>(IQueryable<T> query, bool all, IReadOnlySet<Guid> siteIds, Expression<Func<T, Guid>> siteId)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(siteId);

        if (all)
        {
            return query;
        }

        if (siteIds.Count == 0)
        {
            return query.Where(_ => false);
        }

        // Member access on a constant holder → EF Core parameterizes the list instead of inlining it.
        var holder = new SiteIdList([.. siteIds]);
        var ids = Expression.Property(Expression.Constant(holder), nameof(SiteIdList.Ids));
        var contains = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(Guid)], ids, siteId.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(contains, siteId.Parameters));
    }

    private sealed class SiteIdList(List<Guid> ids)
    {
        public List<Guid> Ids { get; } = ids;
    }
}
