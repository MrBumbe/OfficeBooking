using Microsoft.EntityFrameworkCore;
using OfficeBooking.Infrastructure.Persistence.PostgreSql;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Persistence;

[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class MigrationTests(PostgresWebApplicationFactory factory)
{
    [Fact]
    public async Task Startup_OnEmptyDatabase_AppliesAllMigrations()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;

        var applied = await db.Database.GetAppliedMigrationsAsync();
        var pending = await db.Database.GetPendingMigrationsAsync();

        Assert.Contains(applied, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
        Assert.Empty(pending);
    }

    [Fact]
    public void Model_HasNoChangesMissingFromMigrations()
    {
        var (scope, db) = factory.CreateDbContext();
        using var _ = scope;

        Assert.False(db.Database.HasPendingModelChanges(), "Run 'dotnet ef migrations add' – the model differs from the last migration.");
    }

    [Theory]
    [InlineData(PostgreSqlConstraintNames.BookingDeskOverlap, "x")]
    [InlineData(PostgreSqlConstraintNames.BookingUserOverlap, "x")]
    [InlineData(PostgreSqlConstraintNames.BookingInterval, "c")]
    [InlineData(PostgreSqlConstraintNames.DeskCapacity, "c")]
    [InlineData(PostgreSqlConstraintNames.UserRoleAssignmentScope, "c")]
    public async Task Migration_CreatesNamedConstraints(string constraintName, string constraintType)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;

        var count = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_constraint WHERE conname = {constraintName} AND contype = {constraintType}::\"char\"")
            .SingleAsync();

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Migration_EnablesBtreeGistExtension()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;

        var count = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_extension WHERE extname = 'btree_gist'")
            .SingleAsync();

        Assert.Equal(1, count);
    }
}
