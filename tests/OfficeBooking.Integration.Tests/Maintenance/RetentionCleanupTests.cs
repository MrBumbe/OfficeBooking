using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin.Settings;
using OfficeBooking.Application.Maintenance;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Logging;
using OfficeBooking.Infrastructure.Maintenance;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Maintenance;

/// <summary>
/// Retention cleanup (T20, ADR-051): rows/files older than the retention period are deleted, recent ones kept; guest
/// names of old guest bookings are anonymised (audited without the old name); batching; the hosted job.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class RetentionCleanupTests(PostgresWebApplicationFactory factory)
{
    [Fact]
    public async Task Run_DeletesOldSystemLogsAndAuditEntries_KeepsRecent_InSeveralBatches()
    {
        var settings = await SettingsAsync();
        var now = DateTimeOffset.UtcNow;
        var marker = "retention-" + TestData.UniqueSuffix();
        var (arrange, db) = factory.CreateDbContext();
        await using (arrange)
        {
            for (var i = 0; i < 5; i++)
            {
                db.SystemLogs.Add(Log(now.AddDays(-settings.LogRetentionDays - 1 - i), marker + "-old"));
                db.AuditEntries.Add(Audit(now.AddDays(-settings.AuditRetentionDays - 1 - i), marker + "-old"));
            }

            db.SystemLogs.Add(Log(now.AddDays(-settings.LogRetentionDays + 1), marker + "-recent"));
            db.AuditEntries.Add(Audit(now.AddDays(-settings.AuditRetentionDays + 1), marker + "-recent"));
            await db.SaveChangesAsync();
        }

        var result = await RunAsync(batchSize: 2);

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.True(result.SystemLogsDeleted >= 5);
        Assert.True(result.AuditEntriesDeleted >= 5);
        var (scope, db2) = factory.CreateDbContext();
        await using (scope)
        {
            Assert.Equal(0, await db2.SystemLogs.CountAsync(l => l.CorrelationId == marker + "-old"));
            Assert.Equal(1, await db2.SystemLogs.CountAsync(l => l.CorrelationId == marker + "-recent"));
            Assert.Equal(0, await db2.AuditEntries.CountAsync(a => a.CorrelationId == marker + "-old"));
            Assert.Equal(1, await db2.AuditEntries.CountAsync(a => a.CorrelationId == marker + "-recent"));
        }
    }

    [Fact]
    public async Task Run_AnonymisesOldGuestBookings_KeepsRecentGuestsAndOrdinaryBookings_AuditWithoutName()
    {
        var settings = await SettingsAsync();
        var now = DateTimeOffset.UtcNow;
        var oldEnd = now.AddDays(-settings.GuestDataRetentionDays - 2);
        var recentEnd = now.AddDays(-settings.GuestDataRetentionDays + 2);
        var guestName = "Jane Doe " + TestData.UniqueSuffix();
        Guid oldGuest, oldCancelledGuest, recentGuest, ordinary;
        var (arrange, db) = factory.CreateDbContext();
        await using (arrange)
        {
            var (_, _, desks) = TestData.AddSiteWithDesks(db, 4);
            var host = TestData.AddUser(db);
            var old = Booking.CreateForGuest(desks[0].Id, host.Id, guestName, "Example Corp", oldEnd.AddHours(-8), oldEnd, oldEnd.AddDays(-1));
            var cancelled = Booking.CreateForGuest(desks[1].Id, host.Id, guestName, null, oldEnd.AddHours(-8), oldEnd, oldEnd.AddDays(-1));
            cancelled.Cancel(host.Id, oldEnd.AddDays(-1));
            var recent = Booking.CreateForGuest(desks[2].Id, host.Id, guestName, "Example Corp", recentEnd.AddHours(-8), recentEnd, recentEnd.AddDays(-1));
            var mine = Booking.Create(desks[3].Id, host.Id, oldEnd.AddHours(-8), oldEnd, oldEnd.AddDays(-1));
            db.Bookings.AddRange(old, cancelled, recent, mine);
            await db.SaveChangesAsync();
            (oldGuest, oldCancelledGuest, recentGuest, ordinary) = (old.Id, cancelled.Id, recent.Id, mine.Id);
        }

        var result = await RunAsync(batchSize: 1);

        Assert.NotNull(result);
        Assert.True(result.GuestBookingsAnonymized >= 2);
        var (scope, db2) = factory.CreateDbContext();
        await using (scope)
        {
            var bookings = await db2.Bookings.AsNoTracking()
                .Where(b => b.Id == oldGuest || b.Id == oldCancelledGuest || b.Id == recentGuest || b.Id == ordinary)
                .ToDictionaryAsync(b => b.Id);
            Assert.True(bookings[oldGuest].IsGuestAnonymized);
            Assert.True(bookings[oldCancelledGuest].IsGuestAnonymized);
            Assert.Equal(BookingStatus.Cancelled, bookings[oldCancelledGuest].Status);
            Assert.Equal(guestName, bookings[recentGuest].GuestName);
            Assert.Equal("Example Corp", bookings[recentGuest].GuestCompany);
            Assert.Null(bookings[ordinary].GuestName);

            var audit = await db2.AuditEntries.AsNoTracking()
                .Where(a => a.EntityId == oldGuest.ToString() && a.Action == AuditActions.GuestAnonymized)
                .SingleAsync();
            Assert.Equal("system", audit.Username);
            Assert.Null(audit.OldValues);
            Assert.DoesNotContain(guestName, audit.NewValues, StringComparison.Ordinal);
            Assert.Contains(Booking.AnonymizedGuestName, audit.NewValues, StringComparison.Ordinal);
        }

        // A second run finds nothing new for these bookings (idempotent, no further audit rows).
        await RunAsync(batchSize: 1);
        var (scope3, db3) = factory.CreateDbContext();
        await using (scope3)
        {
            Assert.Equal(1, await db3.AuditEntries.CountAsync(a => a.EntityId == oldGuest.ToString() && a.Action == AuditActions.GuestAnonymized));
        }
    }

    [Fact]
    public async Task Run_DeletesOldRollingLogFiles_KeepsRecentAndUnrelatedFiles()
    {
        var settings = await SettingsAsync();
        Directory.CreateDirectory(factory.LogDirectory);
        var old = Path.Combine(factory.LogDirectory, "officebooking-20200101.log");
        var oldRolled = Path.Combine(factory.LogDirectory, "officebooking-20200102_001.log");
        var recent = Path.Combine(factory.LogDirectory, "officebooking-20200103.log");
        var unrelated = Path.Combine(factory.LogDirectory, "officebooking-notes.log");
        foreach (var file in new[] { old, oldRolled, recent, unrelated })
        {
            await File.WriteAllTextAsync(file, "test");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-settings.LogFileRetentionDays - 5));
        }

        File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddDays(-settings.LogFileRetentionDays + 1));

        var result = await RunAsync(batchSize: 1000);

        Assert.NotNull(result);
        Assert.True(result.LogFilesDeleted >= 2);
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(oldRolled));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(unrelated)); // not a rolled file name
    }

    [Fact]
    public async Task Run_UsesTheStoredSettings()
    {
        var marker = "retention-setting-" + TestData.UniqueSuffix();
        var now = DateTimeOffset.UtcNow;
        var (arrange, db) = factory.CreateDbContext();
        await using (arrange)
        {
            db.SystemLogs.Add(Log(now.AddDays(-12), marker));
            await db.SaveChangesAsync();
        }

        var original = await SetStoredAsync(SystemSettingKeys.LogRetentionDays.Key, "10");
        try
        {
            await RunAsync(batchSize: 1000);
        }
        finally
        {
            await SetStoredAsync(SystemSettingKeys.LogRetentionDays.Key, original);
        }

        var (scope, db2) = factory.CreateDbContext();
        await using (scope)
        {
            Assert.Equal(0, await db2.SystemLogs.CountAsync(l => l.CorrelationId == marker));
        }
    }

    [Fact]
    public async Task Run_IsLoggedWithModuleRetention()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        await RunAsync(batchSize: 1000);

        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            SystemLog? entry = null;
            for (var i = 0; i < 150 && entry is null; i++)
            {
                entry = await db.SystemLogs.AsNoTracking()
                    .Where(l => l.Module == RetentionCleanupService.Module && l.Action == RetentionCleanupService.Action
                                && l.Timestamp >= before && l.Message.StartsWith("Retention cleanup finished"))
                    .FirstOrDefaultAsync();
                if (entry is null)
                {
                    await Task.Delay(100);
                }
            }

            Assert.NotNull(entry);
            Assert.Equal("Information", entry.Level);
        }
    }

    [Fact]
    public async Task Job_RunsTheCleanupAfterTheInitialDelay()
    {
        var settings = await SettingsAsync();
        var marker = "retention-job-" + TestData.UniqueSuffix();
        var (arrange, db) = factory.CreateDbContext();
        await using (arrange)
        {
            db.SystemLogs.Add(Log(DateTimeOffset.UtcNow.AddDays(-settings.LogRetentionDays - 1), marker));
            await db.SaveChangesAsync();
        }

        using var job = new RetentionCleanupJob(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new RetentionJobOptions { Enabled = true, InitialDelay = TimeSpan.Zero, Interval = TimeSpan.FromHours(1) }),
            NullLogger<RetentionCleanupJob>.Instance);
        await job.StartAsync(CancellationToken.None);
        try
        {
            var deleted = false;
            for (var i = 0; i < 100 && !deleted; i++)
            {
                await Task.Delay(100);
                var (scope, check) = factory.CreateDbContext();
                await using (scope)
                {
                    deleted = !await check.SystemLogs.AnyAsync(l => l.CorrelationId == marker);
                }
            }

            Assert.True(deleted, "The job did not delete the old log row within 10 s.");
        }
        finally
        {
            await job.StopAsync(CancellationToken.None);
        }
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private async Task<RetentionCleanupResult?> RunAsync(int batchSize)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var service = ActivatorUtilities.CreateInstance<RetentionCleanupService>(
            scope.ServiceProvider,
            Options.Create(new RetentionCleanupOptions { BatchSize = batchSize }));
        return await service.RunAsync();
    }

    private async Task<RetentionSettings> SettingsAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            return await RetentionSettings.LoadAsync(db, CancellationToken.None);
        }
    }

    /// <summary>Sets (or with <c>null</c> removes) a stored setting; returns the previous value.</summary>
    private async Task<string?> SetStoredAsync(string key, string? value)
    {
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var normalized = Domain.Settings.AppSetting.NormalizeKey(key);
            var row = await db.AppSettings.FirstOrDefaultAsync(s => s.NormalizedKey == normalized);
            var previous = row?.Value;
            var now = factory.Services.GetRequiredService<IClock>().UtcNow;
            if (value is null)
            {
                if (row is not null)
                {
                    db.AppSettings.Remove(row);
                }
            }
            else if (row is null)
            {
                db.AppSettings.Add(Domain.Settings.AppSetting.Create(key, value, null, now));
            }
            else
            {
                row.SetValue(value, now, null);
            }

            await db.SaveChangesAsync();
            return previous;
        }
    }

    private static SystemLog Log(DateTimeOffset timestamp, string correlationId) => new()
    {
        Timestamp = timestamp,
        Level = "Information",
        Message = "Retention test row",
        Module = "Test",
        CorrelationId = correlationId,
    };

    private static AuditEntry Audit(DateTimeOffset timestamp, string correlationId) => new()
    {
        Timestamp = timestamp,
        Username = "system",
        EntityType = "Test",
        EntityId = "1",
        Action = AuditActions.Modified,
        CorrelationId = correlationId,
    };
}
