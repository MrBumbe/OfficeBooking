using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Infrastructure.Persistence.PostgreSql;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Persistence;

/// <summary>
/// The two-role database of <c>deploy/New-OfficeBookingDatabase.sql</c> + the migrations (ADR-014, T36j/PT-021,
/// ADR-073): the app role may not rewrite the audit trail, the database log or the migration history. The database is
/// created with the real deployment script, migrated with the owner role like the installer does, first up to the
/// release before the fix (an existing installation) and then to the latest migration.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class DatabasePrivilegeTests(PostgresWebApplicationFactory factory)
{
    private const string LastMigrationBeforeFix = "20261203150132_BookingHolidayConfirmed";
    private const string OwnerPassword = "owner-test-password";
    private const string AppPassword = "app-test-password";

    private static readonly SemaphoreSlim SetupLock = new(1, 1);
    private static Setup? _setup;

    [Theory]
    [InlineData("UPDATE audit_entries SET entity_type = entity_type WHERE false")]
    [InlineData("TRUNCATE audit_entries")]
    [InlineData("UPDATE system_logs SET message = message WHERE false")]
    [InlineData("TRUNCATE system_logs")]
    [InlineData("INSERT INTO __ef_migrations_history SELECT * FROM __ef_migrations_history WHERE false")]
    [InlineData("UPDATE __ef_migrations_history SET product_version = product_version WHERE false")]
    [InlineData("DELETE FROM __ef_migrations_history WHERE false")]
    [InlineData("CREATE TABLE app_role_table (id int)")]
    public async Task AppRole_IsRefused(string sql)
    {
        var setup = await GetSetupAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(setup.AppConnection, sql));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    [Theory]
    [InlineData("SELECT count(*) FROM audit_entries")]
    [InlineData("INSERT INTO audit_entries SELECT * FROM audit_entries WHERE false")]
    [InlineData("DELETE FROM audit_entries WHERE false")]
    [InlineData("SELECT count(*) FROM system_logs")]
    [InlineData("INSERT INTO system_logs SELECT * FROM system_logs WHERE false")]
    [InlineData("DELETE FROM system_logs WHERE false")]
    [InlineData("SELECT count(*) FROM __ef_migrations_history")]
    [InlineData("UPDATE sites SET name = name WHERE false")]
    [InlineData("DELETE FROM bookings WHERE false")]
    public async Task AppRole_IsAllowed(string sql)
    {
        var setup = await GetSetupAsync();

        await ExecuteAsync(setup.AppConnection, sql);
    }

    [Fact]
    public async Task ExistingInstallation_HadUpdateOnAuditBeforeTheMigration()
    {
        var setup = await GetSetupAsync();

        // Shows that the fix is the migration (an installation upgraded from an older release), not the script.
        Assert.True(setup.AppCouldUpdateAuditBefore);
    }

    [Fact]
    public async Task OwnerRole_KeepsFullRightsOnTheLogTables()
    {
        var setup = await GetSetupAsync();

        await ExecuteAsync(setup.OwnerConnection, "UPDATE audit_entries SET entity_type = entity_type WHERE false");
        await ExecuteAsync(setup.OwnerConnection, "DELETE FROM __ef_migrations_history WHERE false");
    }

    [Fact]
    public async Task RevokeSql_IsIdempotent()
    {
        var setup = await GetSetupAsync();

        await ExecuteAsync(setup.OwnerConnection, OfficeBooking.Migrations.PostgreSql.Migrations.AppRoleLogTablePrivileges.RevokeSql);

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(setup.AppConnection, "UPDATE audit_entries SET entity_type = entity_type WHERE false"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    private async Task<Setup> GetSetupAsync()
    {
        await SetupLock.WaitAsync();
        try
        {
            return _setup ??= await CreateAsync();
        }
        finally
        {
            SetupLock.Release();
        }
    }

    private async Task<Setup> CreateAsync()
    {
        var name = "obp_" + Guid.NewGuid().ToString("N")[..12]; // generated – safe to embed
        var (owner, app) = (name + "_owner", name + "_app");

        // The deployment script as shipped; only the interactive \password prompts are replaced.
        var script = await File.ReadAllTextAsync(FindRepositoryFile("deploy", "New-OfficeBookingDatabase.sql"));
        Assert.Contains("\\password :owner", script, StringComparison.Ordinal);
        Assert.Contains("\\password :app", script, StringComparison.Ordinal);
        script = $"\\set db {name}\n\\set owner {owner}\n\\set app {app}\n" + script
            .Replace("\\password :owner", $"ALTER ROLE :\"owner\" PASSWORD '{OwnerPassword}';", StringComparison.Ordinal)
            .Replace("\\password :app", $"ALTER ROLE :\"app\" PASSWORD '{AppPassword}';", StringComparison.Ordinal);
        await factory.RunPsqlScriptAsync(script);

        var ownerConnection = ConnectionFor(name, owner, OwnerPassword);
        var appConnection = ConnectionFor(name, app, AppPassword);

        var options = PostgreSqlPersistence.Configure(new DbContextOptionsBuilder<AppDbContext>(), ownerConnection).Options;
        await using (var db = new AppDbContext((DbContextOptions<AppDbContext>)options, new PostgreSqlExceptionTranslator()))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(LastMigrationBeforeFix);
        }

        var couldUpdateBefore = await ScalarAsync<bool>(appConnection, "SELECT has_table_privilege('audit_entries', 'UPDATE')");

        await using (var db = new AppDbContext((DbContextOptions<AppDbContext>)options, new PostgreSqlExceptionTranslator()))
        {
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        return new Setup(ownerConnection, appConnection, couldUpdateBefore);
    }

    private string ConnectionFor(string database, string user, string password) =>
        new NpgsqlConnectionStringBuilder(factory.ConnectionString)
        {
            Database = database,
            Username = user,
            Password = password,
            Pooling = false,
        }.ConnectionString;

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static string FindRepositoryFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException("Repository file not found: " + Path.Combine(parts));
    }

    private sealed record Setup(string OwnerConnection, string AppConnection, bool AppCouldUpdateAuditBefore);
}
