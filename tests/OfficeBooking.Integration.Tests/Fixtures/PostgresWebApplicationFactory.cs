using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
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

    public string ConnectionString => _postgres.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        // Starts the host: runs migrations + seed before any test.
        _ = Services;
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
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:OfficeBooking", ConnectionString);
        builder.UseSetting("Database:MigrateAtStartup", "true");
        builder.UseSetting("Database:SeedDevData", "true");
    }
}

[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<PostgresWebApplicationFactory>
{
    public const string Name = "Database";
}
