using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin.Settings;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Application.Maintenance;

/// <summary>
/// Applies the retention settings (T20, ADR-051): deletes old <c>system_logs</c> and <c>audit_entries</c> rows in
/// batches, deletes old rolling log files and anonymises the guest name/company of guest bookings that ended long enough
/// ago. Bookings themselves are never deleted. Run daily by the retention job and on demand from System settings.
/// </summary>
public interface IRetentionCleanupService
{
    /// <summary>
    /// Runs one cleanup. Returns <c>null</c> when a cleanup is already running in this process. Each part runs even if
    /// an earlier part failed; failures are logged (Error) and reported in <see cref="RetentionCleanupResult.FailedParts"/>.
    /// </summary>
    Task<RetentionCleanupResult?> RunAsync(CancellationToken cancellationToken = default);
}

/// <summary>What one cleanup run did.</summary>
public sealed record RetentionCleanupResult(
    int SystemLogsDeleted,
    int AuditEntriesDeleted,
    int LogFilesDeleted,
    int GuestBookingsAnonymized,
    IReadOnlyList<string> FailedParts)
{
    public bool Succeeded => FailedParts.Count == 0;
}

/// <summary>Batch size of the retention deletes (configuration <c>Retention:BatchSize</c>).</summary>
public sealed class RetentionCleanupOptions
{
    public const string SectionName = "Retention";

    public const int DefaultBatchSize = 1000;

    /// <summary>Rows deleted (or bookings anonymised) per statement / save.</summary>
    public int BatchSize { get; set; } = DefaultBatchSize;
}

/// <inheritdoc cref="IRetentionCleanupService"/>
public sealed partial class RetentionCleanupService(
    IAppDbContext db,
    IClock clock,
    ILogFileCleaner logFiles,
    IOptions<RetentionCleanupOptions> options,
    ILogger<RetentionCleanupService> logger) : IRetentionCleanupService
{
    public const string Module = "Retention";
    public const string Action = "Cleanup";

    // One run at a time per process: the daily job and a manual run must not anonymise the same bookings concurrently.
    private static readonly SemaphoreSlim Running = new(1, 1);

    public async Task<RetentionCleanupResult?> RunAsync(CancellationToken cancellationToken = default)
    {
        if (!await Running.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            LogAlreadyRunning();
            return null;
        }

        try
        {
            using var _ = logger.BeginOperation(Module, Action);
            return await RunCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Running.Release();
        }
    }

    private async Task<RetentionCleanupResult> RunCoreAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var now = clock.UtcNow.ToUniversalTime();
        var batchSize = Math.Max(1, options.Value.BatchSize);
        var settings = await RetentionSettings.LoadAsync(db, cancellationToken).ConfigureAwait(false);
        var failed = new List<string>();

        var logCutoff = now.AddDays(-settings.LogRetentionDays);
        var systemLogs = await RunPartAsync("SystemLogs", failed, async () =>
        {
            var total = 0;
            int deleted;
            do
            {
                deleted = await db.SystemLogs
                    .Where(l => l.Timestamp < logCutoff)
                    .OrderBy(l => l.Id)
                    .Take(batchSize)
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
                total += deleted;
            }
            while (deleted == batchSize);

            return total;
        }).ConfigureAwait(false);

        var auditCutoff = now.AddDays(-settings.AuditRetentionDays);
        var auditEntries = await RunPartAsync("AuditEntries", failed, async () =>
        {
            var total = 0;
            int deleted;
            do
            {
                deleted = await db.AuditEntries
                    .Where(a => a.Timestamp < auditCutoff)
                    .OrderBy(a => a.Id)
                    .Take(batchSize)
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
                total += deleted;
            }
            while (deleted == batchSize);

            return total;
        }).ConfigureAwait(false);

        var fileCutoff = now.AddDays(-settings.LogFileRetentionDays);
        var logFilesDeleted = await RunPartAsync("LogFiles", failed, () => Task.FromResult(logFiles.DeleteFilesOlderThan(fileCutoff)))
            .ConfigureAwait(false);

        var guestCutoff = now.AddDays(-settings.GuestDataRetentionDays);
        var guests = await RunPartAsync("GuestData", failed, () => AnonymizeGuestsAsync(guestCutoff, batchSize, cancellationToken))
            .ConfigureAwait(false);

        var result = new RetentionCleanupResult(systemLogs, auditEntries, logFilesDeleted, guests, failed);
        LogFinished(systemLogs, settings.LogRetentionDays, auditEntries, settings.AuditRetentionDays, logFilesDeleted,
            settings.LogFileRetentionDays, guests, settings.GuestDataRetentionDays, failed.Count, stopwatch.ElapsedMilliseconds);
        return result;
    }

    /// <summary>
    /// Bookings are audited: tracked changes (no <c>ExecuteUpdate</c>), so each anonymisation gets an audit row
    /// (<c>GuestAnonymized</c>, without the old values).
    /// </summary>
    private async Task<int> AnonymizeGuestsAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken)
    {
        var anonymizedName = Domain.Bookings.Booking.AnonymizedGuestName;
        var total = 0;
        while (true)
        {
            var batch = await db.Bookings
                .Where(b => b.GuestName != null && b.EndUtc < cutoff
                            && (b.GuestName != anonymizedName || b.GuestCompany != null))
                .OrderBy(b => b.Id)
                .Take(batchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (batch.Count == 0)
            {
                return total;
            }

            foreach (var booking in batch)
            {
                booking.AnonymizeGuest();
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            total += batch.Count;
            if (batch.Count < batchSize)
            {
                return total;
            }
        }
    }

    private async Task<int> RunPartAsync(string part, List<string> failed, Func<Task<int>> work)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPartFailed(ex, part);
            failed.Add(part);
            return 0;
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Retention cleanup finished: {SystemLogsDeleted} system log rows (> {LogRetentionDays} days), "
                  + "{AuditEntriesDeleted} audit rows (> {AuditRetentionDays} days), {LogFilesDeleted} log files "
                  + "(> {LogFileRetentionDays} days), {GuestBookingsAnonymized} guest bookings anonymised "
                  + "(> {GuestDataRetentionDays} days), {FailedParts} failed parts, in {ElapsedMs} ms")]
    private partial void LogFinished(
        int systemLogsDeleted, int logRetentionDays, int auditEntriesDeleted, int auditRetentionDays, int logFilesDeleted,
        int logFileRetentionDays, int guestBookingsAnonymized, int guestDataRetentionDays, int failedParts, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "Retention cleanup part {Part} failed")]
    private partial void LogPartFailed(Exception exception, string part);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retention cleanup skipped: a cleanup is already running")]
    private partial void LogAlreadyRunning();
}
