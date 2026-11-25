using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Domain.Common;
using OfficeBooking.Infrastructure.Persistence.Seeding;

namespace OfficeBooking.Infrastructure.Persistence;

/// <summary>Startup database tasks: apply migrations and seed dev data, as configured in <see cref="DatabaseOptions"/>.</summary>
public static class DatabaseInitializer
{
    /// <summary>
    /// Applies pending migrations (<see cref="DatabaseOptions.MigrateAtStartup"/>) and seeds fictional data into an empty
    /// database (<see cref="DatabaseOptions.SeedDevData"/>). Does nothing when both are off (Production default).
    /// </summary>
    public static async Task InitializeDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        if (!options.MigrateAtStartup && !options.SeedDevData)
        {
            return;
        }

        var scope = services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseInitializer).FullName!);
            using var logScope = logger.BeginScope(new Dictionary<string, object> { ["Module"] = "Database", ["Action"] = "Initialize" });

            if (options.MigrateAtStartup)
            {
                var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
                if (pending.Count > 0)
                {
                    logger.LogInformation("Applying {Count} pending migration(s): {Migrations}", pending.Count, pending);
                    await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            if (options.SeedDevData)
            {
                var clock = scope.ServiceProvider.GetRequiredService<IClock>();
                var seeded = await DevDataSeeder.SeedAsync(db, clock.UtcNow, cancellationToken).ConfigureAwait(false);
                if (seeded)
                {
                    logger.LogInformation("Seeded fictional development data");
                }
            }
        }
    }
}
