using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Holidays;

namespace OfficeBooking.Infrastructure.Email;

/// <summary>Schedule of <see cref="ReportMailJob"/> (configuration section <c>ReportMail</c>, like the rest of the e-mail settings).</summary>
public sealed class ReportMailJobOptions
{
    public const string SectionName = ReportMailOptions.SectionName;

    /// <summary>Wait after startup before the first check.</summary>
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How often the job checks for due e-mails and retries (the send time is per site and month).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(15);
}

/// <summary>
/// Runs <see cref="IReportMailService"/> every <see cref="ReportMailJobOptions.Interval"/> when
/// <see cref="ReportMailOptions.Enabled"/> (T30, ADR-056). Each run has its own DI scope (fresh DbContext, actor
/// <c>system</c>). A failing run is logged and tried again at the next interval; it never stops the host. Enable it on one
/// server only when the app runs on several.
/// </summary>
public sealed partial class ReportMailJob(
    IServiceScopeFactory scopes,
    IOptions<ReportMailOptions> mailOptions,
    IOptions<ReportMailJobOptions> options,
    ILogger<ReportMailJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!mailOptions.Value.Enabled)
        {
            LogDisabled();
            return;
        }

        var settings = options.Value;
        var interval = settings.Interval > TimeSpan.Zero ? settings.Interval : TimeSpan.FromMinutes(15);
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
        using (logger.BeginOperation(ReportMailService.Module, ReportMailService.Action))
        {
            try
            {
                var scope = scopes.CreateAsyncScope();
                await using (scope.ConfigureAwait(false))
                {
                    await scope.ServiceProvider.GetRequiredService<IReportMailService>().RunAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogRunFailed(ex);
            }
        }

        // Holiday reminder (T33): same switch, schedule and SMTP server; its own scope, so one failing does not stop the other.
        using (logger.BeginOperation(HolidayReminderService.Module, HolidayReminderService.Action))
        {
            try
            {
                var scope = scopes.CreateAsyncScope();
                await using (scope.ConfigureAwait(false))
                {
                    await scope.ServiceProvider.GetRequiredService<IHolidayReminderService>().RunAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogReminderRunFailed(ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Report e-mail job is disabled (ReportMail:Enabled = false)")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Error, Message = "Report e-mail run failed")]
    private partial void LogRunFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Holiday reminder run failed")]
    private partial void LogReminderRunFailed(Exception exception);
}
