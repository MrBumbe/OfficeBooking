using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Application.Admin;

/// <summary>A site the current user administers or manages.</summary>
/// <remarks>
/// <para><c>IsManagerOnly</c>: The user is Site Manager (not Site Admin) of this site.</para>
/// </remarks>
public sealed record AdministeredSite(Guid Id, string Name, string Code, bool IsActive, bool IsManagerOnly = false);

/// <summary>Data for the admin start page.</summary>
public interface IAdminOverviewQueries
{
    /// <summary>Sites in the current user's <see cref="IAccessScope"/> (incl. managed sites), ordered by name.</summary>
    Task<IReadOnlyList<AdministeredSite>> ListAdministeredSitesAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IAdminOverviewQueries"/>
public sealed class AdminOverviewQueries(IAppDbContext db, IAccessScope scope) : IAdminOverviewQueries
{
    public async Task<IReadOnlyList<AdministeredSite>> ListAdministeredSitesAsync(CancellationToken cancellationToken = default)
    {
        var sites = await db.Sites.AsNoTracking()
            .WhereManageable(scope, s => s.Id)
            .OrderBy(s => s.Name)
            .Select(s => new AdministeredSite(s.Id, s.Name, s.Code, s.IsActive, false))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. sites.Select(s => s with { IsManagerOnly = !scope.CanAdministerSite(s.Id) })];
    }
}
