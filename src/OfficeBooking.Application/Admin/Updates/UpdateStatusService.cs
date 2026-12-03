using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Application.Admin.Updates;

/// <summary>Version and update status for the System settings page (T35e).</summary>
/// <param name="RunningVersion">The version of the running app.</param>
/// <param name="Commit">Its git commit (shortened), when known.</param>
/// <param name="Updater">What the server updater reported.</param>
/// <param name="NewerRelease">The newest release the updater has seen, when it is newer than the running version.</param>
/// <param name="IsStale">
/// A scheduled task exists but the status file is older than <see cref="UpdateStatusService.StaleAfter"/>: the task
/// probably does not run.
/// </param>
/// <param name="InstalledVersionDiffers">
/// The updater recorded another installed version than the one running (installed by hand since, or the app pool has not
/// been restarted).
/// </param>
public sealed record UpdateStatusDetails(
    string RunningVersion,
    string? Commit,
    UpdaterStatusRead Updater,
    UpdaterLatestRelease? NewerRelease,
    bool IsStale,
    bool InstalledVersionDiffers);

/// <summary>
/// Installed version and the server updater's status (T35e, ADR-064) for Global Admins. Read-only: the app cannot start,
/// configure or change server updates (the updater runs as SYSTEM with its own credentials).
/// </summary>
public interface IUpdateStatusService
{
    Task<AdminResult<UpdateStatusDetails>> GetAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IUpdateStatusService"/>
public sealed partial class UpdateStatusService(
    IAccessScope scope,
    IUpdaterStatusSource source,
    IAppVersion version,
    IClock clock,
    ILogger<UpdateStatusService> logger) : IUpdateStatusService
{
    /// <summary>A daily task writes the file every day; older than this = the task did not run (twice).</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(50);

    public async Task<AdminResult<UpdateStatusDetails>> GetAsync(CancellationToken cancellationToken = default)
    {
        if (!scope.IsGlobalAdmin)
        {
            LogForbidden("ViewUpdateStatus");
            return AdminResult<UpdateStatusDetails>.From(AdminResult.Forbidden());
        }

        var read = await source.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (read.State == UpdaterStatusState.Unreadable)
        {
            LogUnreadable(read.Location, read.Problem);
        }

        return AdminResult<UpdateStatusDetails>.Ok(Describe(version, read, clock.UtcNow));
    }

    /// <summary>Compares the running version with what the updater reported.</summary>
    public static UpdateStatusDetails Describe(IAppVersion app, UpdaterStatusRead read, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(read);
        var running = ReleaseVersion.TryParse(app.Version);
        var status = read.Status;

        UpdaterLatestRelease? newer = null;
        if (status?.LatestRelease is { } latest && ReleaseVersion.TryParse(latest.Version) is { } latestVersion
            && running is not null && latestVersion > running)
        {
            newer = latest;
        }

        var stale = status is { ScheduleTime: not null } && now - status.WrittenAt > StaleAfter;
        var differs = status?.InstalledVersion is { } installed && running is not null
                      && ReleaseVersion.TryParse(installed) is { } installedVersion && installedVersion.CompareTo(running) != 0;
        return new UpdateStatusDetails(app.Version, app.Commit, read, newer, stale, differs);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {Action} denied: Global Admin only")]
    private partial void LogForbidden(string action);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Updater status file {Location} could not be read: {Problem}")]
    private partial void LogUnreadable(string? location, string? problem);
}
