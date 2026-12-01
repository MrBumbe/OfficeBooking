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
    /// <summary>Global Admin, or Site Admin / Site Manager / Power User of at least one site (may open the admin area).</summary>
    public static bool IsAnyAdmin(this IAccessScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsGlobalAdmin || scope.AdministeredSiteIds.Count > 0 || scope.ManagedSiteIds.Count > 0
               || scope.PowerUserSiteIds.Count > 0;
    }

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
    /// administrators, managers and Power Users and Global Admins always; others through a grant that covers the day.
    /// For "may the user see the site now" pass the site's today.
    /// </summary>
    public static bool CanBookOnSite(this IAccessScope scope, Guid siteId, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.CanManageBookings(siteId)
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
