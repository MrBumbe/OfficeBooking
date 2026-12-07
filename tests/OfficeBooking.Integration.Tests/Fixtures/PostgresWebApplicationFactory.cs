using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OfficeBooking.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace OfficeBooking.Integration.Tests.Fixtures;

/// <summary>
/// Runs the web app in the <c>Testing</c> environment against a throw-away PostgreSQL container
/// (Testcontainers). The app's startup path applies the migrations and seeds the fictional dev data,
/// exactly as in Development. Shared by all tests in the <see cref="DatabaseCollection"/>.
/// </summary>
public sealed class PostgresWebApplicationFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("officebooking_test")
        .Build();

    public PostgresWebApplicationFactory()
    {
        // HTTPS like production: the antiforgery cookie is Secure (T22) and is not sent back over plain HTTP.
        ClientOptions.BaseAddress = new Uri("https://localhost/");
    }

    public string ConnectionString => _postgres.GetConnectionString();

    /// <summary>Folder of the rolling log file of this test run (deleted on dispose).</summary>
    public string LogDirectory { get; } = Path.Combine(Path.GetTempPath(), "officebooking-tests", Guid.NewGuid().ToString("N"));

    /// <summary>Server updater status file the app reads (T35e) – absent unless a test writes it.</summary>
    public string UpdateStatusFile => Path.Combine(LogDirectory, "update-status.json");

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        // Starts the host: runs migrations + seed before any test.
        _ = Services;
    }

    /// <summary>
    /// Creates a new, empty database in the same container and returns its connection string – for tests that need a
    /// database without the seeded data (e.g. bootstrap admin on a fresh installation). The app migrates it on startup.
    /// </summary>
    public async Task<string> CreateEmptyDatabaseAsync()
    {
        var name = "ob_" + Guid.NewGuid().ToString("N")[..12]; // generated – safe to embed
        var result = await _postgres.ExecScriptAsync($"CREATE DATABASE {name};");
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Could not create test database: {result.Stderr}");
        }

        return new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
    }

    /// <summary>Runs a psql script in the container as the superuser (e.g. the deployment's database script, T36j).</summary>
    public async Task RunPsqlScriptAsync(string script)
    {
        var result = await _postgres.ExecScriptAsync(script);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"psql script failed ({result.ExitCode}): {result.Stderr}");
        }
    }

    /// <summary>Creates a scope with a fresh <see cref="AppDbContext"/>. Dispose the scope after use.</summary>
    public (AsyncServiceScope Scope, AppDbContext Db) CreateDbContext()
    {
        var scope = Services.CreateAsyncScope();
        return (scope, scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await base.DisposeAsync();
        try
        {
            Directory.Delete(LogDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort – a file may still be open by a host that has not been disposed yet.
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:OfficeBooking", ConnectionString);
        builder.UseSetting("Database:MigrateAtStartup", "true");
        builder.UseSetting("Database:SeedDevData", "true");

        // Every request is signed in as the seeded DefaultUser unless a test picks another user (header
        // X-Dev-Impersonate) or replaces authentication (TestAuthentication). Directory = fictional accounts.
        builder.UseSetting("DevImpersonation:Enabled", "true");
        builder.UseSetting("DevImpersonation:DefaultUser", DefaultUser);
        builder.UseSetting("Directory:Provider", "Fake");
        builder.UseSetting("Retention:Enabled", "false"); // tests run IRetentionCleanupService directly
        builder.UseSetting("Authorization:GlobalAdminGroups:0", GlobalAdminGroup);
        builder.ConfigureServices(s => s.AddSingleton<IStartupFilter, ConnectionItemsStartupFilter>());

        // Logging: file into a per-run temp folder; database sink flushes quickly so tests can read system_logs.
        // In-memory source, not UseSetting: UseSetting gives the parent key "Serilog:WriteTo:File" the value "", which
        // Serilog reads as a (blank) sink name.
        builder.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Serilog:WriteTo:File:Args:path"] = Path.Combine(LogDirectory, "officebooking-.log"),
        }));
        builder.UseSetting("SystemLogs:Period", "00:00:00.200");
        builder.UseSetting("Updater:StatusFile", UpdateStatusFile);
    }

    /// <summary>Directory group configured as Global Admin group (the fake directory puts test.globaladmin in it).</summary>
    public const string GlobalAdminGroup = "OB-GlobalAdmins";

    /// <summary>Seeded user every client acts as by default.</summary>
    public const string DefaultUser = "DOMAIN\\test.user1";
}

[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<PostgresWebApplicationFactory>
{
    public const string Name = "Database";
}
