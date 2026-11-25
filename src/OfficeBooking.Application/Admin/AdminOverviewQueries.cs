using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Application.Admin;

/// <summary>A site the current user administers.</summary>
public sealed record AdministeredSite(Guid Id, string Name, string Code, bool IsActive);

/// <summary>Data for the admin start page.</summary>
public interface IAdminOverviewQueries
{
    /// <summary>Sites in the current user's <see cref="IAccessScope"/>, ordered by name.</summary>
    Task<IReadOnlyList<AdministeredSite>> ListAdministeredSitesAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IAdminOverviewQueries"/>
public sealed class AdminOverviewQueries(IAppDbContext db, IAccessScope scope) : IAdminOverviewQueries
{
    public async Task<IReadOnlyList<AdministeredSite>> ListAdministeredSitesAsync(CancellationToken cancellationToken = default) =>
        await db.Sites.AsNoTracking()
            .WhereAdministrable(scope, s => s.Id)
            .OrderBy(s => s.Name)
            .Select(s => new AdministeredSite(s.Id, s.Name, s.Code, s.IsActive))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
}
