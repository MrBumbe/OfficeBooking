using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Infrastructure.Persistence.Seeding;

namespace OfficeBooking.Infrastructure.Persistence;

/// <summary>
/// Creates the first-run reference data (<see cref="ReferenceDataSeeder"/>) shortly after startup, in every environment
/// (T24, ADR-059). Runs in the background so that an unreachable database never delays or fails the startup; a failed
/// attempt is logged as Warning and retried (<see cref="DatabaseOptions.ReferenceDataRetryDelay"/>, at most
/// <see cref="DatabaseOptions.ReferenceDataMaxAttempts"/> attempts). Until the row exists the booking policy resolver
/// uses the same built-in defaults, so bookings work either way.
/// </summary>
public sealed partial class ReferenceDataJob(
    IServiceScopeFactory scopes,
    IOptions<DatabaseOptions> options,
    ILogger<ReferenceDataJob> logger) : BackgroundService
{
    public const string Module = "Database";
    public const string Action = "EnsureReferenceData";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.EnsureReferenceData)
        {
            return;
        }

        var maxAttempts = Math.Max(1, settings.ReferenceDataMaxAttempts);
        var retryDelay = settings.ReferenceDataRetryDelay > TimeSpan.Zero ? settings.ReferenceDataRetryDelay : TimeSpan.FromMinutes(1);
        using var _ = logger.BeginOperation(Module, Action);
        try
        {
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (await TryRunOnceAsync(attempt, maxAttempts, stoppingToken).ConfigureAwait(false))
                {
                    return;
                }

                if (attempt < maxAttempts)
                {
                    await Task.Delay(retryDelay, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutting down.
        }
    }

    private async Task<bool> TryRunOnceAsync(int attempt, int maxAttempts, CancellationToken stoppingToken)
    {
        try
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (await ReferenceDataSeeder.EnsureAsync(db, stoppingToken).ConfigureAwait(false))
                {
                    LogGlobalPolicyCreated();
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            if (attempt < maxAttempts)
            {
                LogAttemptFailed(ex, attempt, maxAttempts);
            }
            else
            {
                LogGaveUp(ex, maxAttempts);
            }

            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Created the global default booking policy with the built-in defaults (first run)")]
    private partial void LogGlobalPolicyCreated();

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Reference data check failed (attempt {Attempt} of {MaxAttempts}); retrying – built-in defaults apply meanwhile")]
    private partial void LogAttemptFailed(Exception exception, int attempt, int maxAttempts);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Reference data check failed {MaxAttempts} times; giving up until the next start – built-in defaults apply")]
    private partial void LogGaveUp(Exception exception, int maxAttempts);
}
