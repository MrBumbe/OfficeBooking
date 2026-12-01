using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Maintenance;

namespace OfficeBooking.Infrastructure.Maintenance;

/// <summary>Schedule of <see cref="RetentionCleanupJob"/> (configuration section <c>Retention</c>, same as the batch size).</summary>
public sealed class RetentionJobOptions
{
    public const string SectionName = RetentionCleanupOptions.SectionName;

    /// <summary>Off in the Testing environment (tests run the service directly).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Wait after startup before the first run (lets the app warm up; avoids work on short-lived recycles).</summary>
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan Interval { get; set; } = TimeSpan.FromDays(1);
}

/// <summary>
/// Runs <see cref="IRetentionCleanupService"/> once after <see cref="RetentionJobOptions.InitialDelay"/> and then every
/// <see cref="RetentionJobOptions.Interval"/> (T20, ADR-051). Each run uses its own DI scope (fresh DbContext, actor
/// <c>system</c>). A failing run is logged and retried at the next interval; it never stops the host.
/// </summary>
public sealed partial class RetentionCleanupJob(
    IServiceScopeFactory scopes,
    IOptions<RetentionJobOptions> options,
    ILogger<RetentionCleanupJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            LogDisabled();
            return;
        }

        var interval = settings.Interval > TimeSpan.Zero ? settings.Interval : TimeSpan.FromDays(1);
        try
        {
            await Task.Delay(settings.InitialDelay > TimeSpan.Zero ? settings.InitialDelay : TimeSpan.Zero, stoppingToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(interval);
            do
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutting down.
        }
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        using var _ = logger.BeginOperation(RetentionCleanupService.Module, RetentionCleanupService.Action);
        try
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await scope.ServiceProvider.GetRequiredService<IRetentionCleanupService>().RunAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            LogRunFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention cleanup job is disabled (Retention:Enabled = false)")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Error, Message = "Retention cleanup run failed")]
    private partial void LogRunFailed(Exception exception);
}
