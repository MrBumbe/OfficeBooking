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

    /// <summary>Sites the user administers as Site Admin (explicit assignments; empty for regular users).</summary>
    IReadOnlySet<Guid> AdministeredSiteIds { get; }
}

/// <summary>Checks and query filters based on an <see cref="IAccessScope"/>.</summary>
public static class AccessScopeExtensions
{
    /// <summary>Global Admin or Site Admin of at least one site.</summary>
    public static bool IsAnyAdmin(this IAccessScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsGlobalAdmin || scope.AdministeredSiteIds.Count > 0;
    }

    public static bool CanAdministerSite(this IAccessScope scope, Guid siteId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsGlobalAdmin || scope.AdministeredSiteIds.Contains(siteId);
    }

    /// <summary>
    /// Restricts <paramref name="query"/> to rows whose site (selected by <paramref name="siteId"/>) the user administers:
    /// unfiltered for Global Admins, nothing for non-admins. The site id list is sent as a query parameter.
    /// </summary>
    public static IQueryable<T> WhereAdministrable<T>(this IQueryable<T> query, IAccessScope scope, Expression<Func<T, Guid>> siteId)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(siteId);

        if (scope.IsGlobalAdmin)
        {
            return query;
        }

        if (scope.AdministeredSiteIds.Count == 0)
        {
            return query.Where(_ => false);
        }

        // Member access on a constant holder → EF Core parameterizes the list instead of inlining it.
        var holder = new SiteIdList([.. scope.AdministeredSiteIds]);
        var ids = Expression.Property(Expression.Constant(holder), nameof(SiteIdList.Ids));
        var contains = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(Guid)], ids, siteId.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(contains, siteId.Parameters));
    }

    private sealed class SiteIdList(List<Guid> ids)
    {
        public List<Guid> Ids { get; } = ids;
    }
}
