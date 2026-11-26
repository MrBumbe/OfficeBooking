using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Infrastructure.Persistence.Interceptors;

namespace OfficeBooking.Infrastructure.Persistence.PostgreSql;

/// <summary>Registers <see cref="AppDbContext"/> for PostgreSQL (Npgsql).</summary>
internal static class PostgreSqlPersistence
{
    /// <summary>Assembly holding the PostgreSQL migrations (ADR-019).</summary>
    public const string MigrationsAssembly = "OfficeBooking.Migrations.PostgreSql";

    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public static IServiceCollection AddPostgreSqlPersistence(this IServiceCollection services, string connectionString)
    {
        services.AddSingleton<IDbExceptionTranslator, PostgreSqlExceptionTranslator>();
        services.AddScoped<IBookingWriteLock, PostgreSqlBookingWriteLock>();
        services.AddDbContext<AppDbContext>((sp, options) => Configure(options, connectionString)
            .AddInterceptors(
                sp.GetRequiredService<AuditableEntityStampInterceptor>(),
                sp.GetRequiredService<AuditSaveChangesInterceptor>()));
        return services;
    }

    /// <summary>Provider options shared by the app and tests that build a context by hand.</summary>
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options
            .UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsAssembly(MigrationsAssembly)
                .MigrationsHistoryTable(MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention()
            .ReplaceService<IModelCustomizer, PostgreSqlModelCustomizer>()
            .ConfigureAppLogging();
    }
}
