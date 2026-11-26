using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Persistence;

/// <summary><see cref="AccessScopeExtensions.WhereAdministrable{T}"/> translated by EF Core against PostgreSQL.</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class AccessScopeQueryTests(PostgresWebApplicationFactory factory)
{
    [Fact]
    public async Task AdministeredSites_AreFilteredByScope()
    {
        Guid ownSite;
        Guid otherSite;
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            ownSite = TestData.AddSiteWithDesks(db, 0).Site.Id;
            otherSite = TestData.AddSiteWithDesks(db, 0).Site.Id;
            await db.SaveChangesAsync();
        }

        var global = await ListAsync(new Scope(true));
        var siteAdmin = await ListAsync(new Scope(false, ownSite));
        var none = await ListAsync(new Scope(false));

        Assert.Contains(ownSite, global);
        Assert.Contains(otherSite, global);
        Assert.Equal([ownSite], siteAdmin);
        Assert.Empty(none);
    }

    private async Task<List<Guid>> ListAsync(IAccessScope accessScope)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var sites = await new AdminOverviewQueries(db, accessScope).ListAdministeredSitesAsync();
        return [.. sites.Select(s => s.Id)];
    }

    private sealed class Scope(bool isGlobalAdmin, params Guid[] siteIds) : IAccessScope
    {
        public bool IsGlobalAdmin { get; } = isGlobalAdmin;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = siteIds.ToHashSet();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = new HashSet<Guid>();
    }
}
