using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Maintenance;
using OfficeBooking.Domain.Common;
using OfficeBooking.Infrastructure.Logging;
using OfficeBooking.Infrastructure.Maintenance;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Infrastructure.Persistence.Interceptors;
using OfficeBooking.Infrastructure.Persistence.PostgreSql;
using OfficeBooking.Infrastructure.Reports;
using OfficeBooking.Infrastructure.Security;
using OfficeBooking.Infrastructure.Security.Directory;

namespace OfficeBooking.Infrastructure;

/// <summary>Registers infrastructure services (database, directory, health checks, ...). Called from the composition root only.</summary>
public static class DependencyInjection
{
    /// <summary>Name of the connection string (<c>ConnectionStrings:OfficeBooking</c>).</summary>
    public const string ConnectionStringName = "OfficeBooking";

    /// <summary>Health check tag for checks that need the database.</summary>
    public const string DatabaseHealthTag = "db";

    /// <summary>Environment name used by integration and E2E tests.</summary>
    public const string TestingEnvironment = "Testing";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var connectionString = GetRequiredConnectionString(configuration);
        var databaseOptions = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new DatabaseOptions();
        ValidateDatabaseOptions(databaseOptions, environment);

        services.AddOptions<DatabaseOptions>().Bind(configuration.GetSection(DatabaseOptions.SectionName));
        services.AddSingleton<IClock, SystemClock>();
        services.TryAddScoped<ICurrentActor, SystemActor>();
        services.TryAddSingleton<ICorrelationContext, NoCorrelationContext>();
        services.AddScoped<AuditableEntityStampInterceptor>();
        services.AddScoped<AuditSaveChangesInterceptor>();
        AddDirectory(services, configuration, environment);

        // Retention (T20, ADR-051): daily cleanup job + old rolling log files.
        services.AddOptions<RetentionCleanupOptions>().Bind(configuration.GetSection(RetentionCleanupOptions.SectionName));
        services.AddOptions<RetentionJobOptions>().Bind(configuration.GetSection(RetentionJobOptions.SectionName));
        services.AddSingleton<ILogFileCleaner, LogFileCleaner>();
        services.AddHostedService<RetentionCleanupJob>();

        // Monthly report PDF (T29, ADR-055).
        services.AddSingleton<IMonthlyReportPdfRenderer, MigraDocMonthlyReportPdfRenderer>();

        // Only PostgreSQL is implemented (ADR-019); ValidateDatabaseOptions rejects anything else.
        services.AddPostgreSqlPersistence(connectionString);
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddHealthChecks()
            .AddNpgSql(
                connectionString,
                name: "database",
                failureStatus: HealthStatus.Unhealthy,
                tags: [DatabaseHealthTag],
                timeout: TimeSpan.FromSeconds(5));

        return services;
    }

    private static void AddDirectory(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection(DirectoryOptions.SectionName).Get<DirectoryOptions>() ?? new DirectoryOptions();
        services.AddOptions<DirectoryOptions>().Bind(configuration.GetSection(DirectoryOptions.SectionName));

        if (string.Equals(options.Provider, DirectoryProviders.Fake, StringComparison.OrdinalIgnoreCase))
        {
            if (!environment.IsDevelopment() && !environment.IsEnvironment(TestingEnvironment))
            {
                throw new InvalidOperationException(
                    $"'{DirectoryOptions.SectionName}:Provider' = '{DirectoryProviders.Fake}' returns fictional accounts and is only allowed in " +
                    $"Development or {TestingEnvironment} (current environment: '{environment.EnvironmentName}').");
            }

            services.AddSingleton<IDirectoryService>(_ => new FakeDirectoryService());
        }
        else if (string.Equals(options.Provider, DirectoryProviders.ActiveDirectory, StringComparison.OrdinalIgnoreCase))
        {
            if (OperatingSystem.IsWindows())
            {
                services.AddSingleton<IDirectoryService, ActiveDirectoryDirectoryService>();
            }
            else
            {
                services.AddSingleton<IDirectoryService, UnavailableDirectoryService>();
            }
        }
        else
        {
            throw new InvalidOperationException(
                $"Directory provider '{options.Provider}' is not supported (setting '{DirectoryOptions.SectionName}:Provider'). " +
                $"Supported: '{DirectoryProviders.ActiveDirectory}', '{DirectoryProviders.Fake}' (Development/{TestingEnvironment} only).");
        }
    }

    private static void ValidateDatabaseOptions(DatabaseOptions options, IHostEnvironment environment)
    {
        if (!string.Equals(options.Provider, DatabaseProviders.PostgreSql, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Database provider '{options.Provider}' is not supported (setting '{DatabaseOptions.SectionName}:Provider'). " +
                $"Supported: '{DatabaseProviders.PostgreSql}'. SQL Server support is prepared but not implemented (ADR-019).");
        }

        if (options.SeedDevData && !environment.IsDevelopment() && !environment.IsEnvironment(TestingEnvironment))
        {
            throw new InvalidOperationException(
                $"'{DatabaseOptions.SectionName}:SeedDevData' inserts fictional users with admin roles and is only allowed in " +
                $"Development or {TestingEnvironment} (current environment: '{environment.EnvironmentName}').");
        }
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
