using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Infrastructure;

/// <summary>Registers infrastructure services (database, health checks, ...). Called from the composition root only.</summary>
public static class DependencyInjection
{
    /// <summary>Name of the connection string (<c>ConnectionStrings:OfficeBooking</c>).</summary>
    public const string ConnectionStringName = "OfficeBooking";

    /// <summary>Health check tag for checks that need the database.</summary>
    public const string DatabaseHealthTag = "db";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = GetRequiredConnectionString(configuration);

        services.AddSingleton<IClock, SystemClock>();

        services.AddHealthChecks()
            .AddNpgSql(
                connectionString,
                name: "database",
                failureStatus: HealthStatus.Unhealthy,
                tags: [DatabaseHealthTag],
                timeout: TimeSpan.FromSeconds(5));

        return services;
    }

    private static string GetRequiredConnectionString(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured. " +
                "Development: run 'scripts/dev-db.ps1 up' (stores it in user-secrets). " +
                $"Other environments: set the environment variable 'ConnectionStrings__{ConnectionStringName}'.");
        }

        return connectionString;
    }
}
