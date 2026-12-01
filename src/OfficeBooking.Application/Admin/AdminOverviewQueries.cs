using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Admin;

/// <summary>A site in the current user's admin scope.</summary>
/// <remarks>
/// <para><c>Role</c>: The user's role on this site – <see cref="AppRole.GlobalAdmin"/>, <see cref="AppRole.SiteAdmin"/>,
/// <see cref="AppRole.SiteManager"/>, <see cref="AppRole.PowerUser"/> or <see cref="AppRole.GroupManager"/> (ADR-053).</para>
/// </remarks>
public sealed record AdministeredSite(Guid Id, string Name, string Code, bool IsActive, AppRole Role = AppRole.SiteAdmin);

/// <summary>Data for the admin start page.</summary>
public interface IAdminOverviewQueries
{
    /// <summary>Sites in the current user's <see cref="IAccessScope"/> (any site role), ordered by name.</summary>
    Task<IReadOnlyList<AdministeredSite>> ListAdministeredSitesAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IAdminOverviewQueries"/>
public sealed class AdminOverviewQueries(IAppDbContext db, IAccessScope scope) : IAdminOverviewQueries
{
    public async Task<IReadOnlyList<AdministeredSite>> ListAdministeredSitesAsync(CancellationToken cancellationToken = default)
    {
        // Booking managers' sites plus the sites where the user owns a team (T27).
        List<Guid> teamSites = [.. scope.TeamMemberIds.Keys];
        var managed = db.Sites.AsNoTracking().WhereBookingsManageable(scope, s => s.Id).Select(s => s.Id);
        var sites = await db.Sites.AsNoTracking()
            .Where(s => managed.Contains(s.Id) || teamSites.Contains(s.Id))
            .OrderBy(s => s.Name)
            .Select(s => new AdministeredSite(s.Id, s.Name, s.Code, s.IsActive, AppRole.SiteAdmin))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. sites.Select(s => s with { Role = RoleOn(s.Id) })];
    }

    private AppRole RoleOn(Guid siteId) =>
        scope.IsGlobalAdmin ? AppRole.GlobalAdmin
        : scope.AdministeredSiteIds.Contains(siteId) ? AppRole.SiteAdmin
        : scope.ManagedSiteIds.Contains(siteId) ? AppRole.SiteManager
        : scope.PowerUserSiteIds.Contains(siteId) ? AppRole.PowerUser
        : AppRole.GroupManager;
}
