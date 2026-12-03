namespace OfficeBooking.Application.Admin.Updates;

/// <summary>
/// What the server updater reported last (T35e, ADR-064): the status file <c>Update-OfficeBooking.ps1</c> writes after
/// every run and every configuration change. Only the updater (administrators/SYSTEM) can write it; the app pool reads it.
/// </summary>
/// <param name="WrittenAt">When the updater wrote the file.</param>
/// <param name="InstalledVersion">The version in <c>app\version.txt</c> when the file was written.</param>
/// <param name="AutomaticUpdates">The server's policy (<c>MinorAndPatch</c>, <c>PatchOnly</c>, <c>CheckOnly</c>, ...).</param>
/// <param name="ScheduleTime">Daily time (server time, HH:mm) of the scheduled task; <c>null</c> = no scheduled task.</param>
/// <param name="LastRun">The last update/check run; <c>null</c> = never run.</param>
/// <param name="LatestRelease">The newest release seen on GitHub; <c>null</c> = never checked (or only local packages).</param>
/// <param name="Blocked">A release that is not installed automatically because its update was rolled back.</param>
public sealed record UpdaterStatus(
    DateTimeOffset WrittenAt,
    string? InstalledVersion,
    string? AutomaticUpdates,
    string? ScheduleTime,
    UpdaterRun? LastRun,
    UpdaterLatestRelease? LatestRelease,
    UpdaterBlock? Blocked);

/// <summary>One updater run (<c>Updated</c>, <c>UpToDate</c>, <c>UpdateAvailable</c>, <c>Failed</c>, <c>RolledBack</c>, <c>RollbackFailed</c>).</summary>
public sealed record UpdaterRun(DateTimeOffset? Time, string Result, string? From, string? Target, string? Message, string? LogFile)
{
    public const string Updated = "Updated";
    public const string UpToDate = "UpToDate";
    public const string UpdateAvailable = "UpdateAvailable";
    public const string Failed = "Failed";
    public const string RolledBack = "RolledBack";
    public const string RollbackFailed = "RollbackFailed";
}

/// <summary>The newest release the updater saw on GitHub.</summary>
/// <param name="Version">Release version, e.g. <c>1.4.0</c>.</param>
/// <param name="CheckedAt">When the updater last asked GitHub.</param>
/// <param name="Url">The release page on GitHub.</param>
public sealed record UpdaterLatestRelease(string Version, DateTimeOffset? CheckedAt, string? Url);

/// <summary>A release the scheduled updater skips until an update succeeds.</summary>
/// <param name="Target">The release that is skipped by unattended runs.</param>
/// <param name="Result"><c>RolledBack</c> or <c>RollbackFailed</c>.</param>
public sealed record UpdaterBlock(string Target, string Result);

public enum UpdaterStatusState
{
    /// <summary>No status file location is known (development, or not installed with the installer).</summary>
    NotConfigured,

    /// <summary>The file does not exist: the updater has not been set up (or has not run since T35e).</summary>
    Missing,

    /// <summary>The file exists but cannot be read or parsed.</summary>
    Unreadable,

    Available,
}

/// <summary>Result of reading the status file.</summary>
/// <param name="State">Whether the file could be read.</param>
/// <param name="Status">The content (<see cref="UpdaterStatusState.Available"/> only).</param>
/// <param name="Location">The file path (shown to Global Admins so they know where to look).</param>
/// <param name="Problem">Why the file could not be read (<see cref="UpdaterStatusState.Unreadable"/>).</param>
public sealed record UpdaterStatusRead(UpdaterStatusState State, UpdaterStatus? Status, string? Location, string? Problem)
{
    public static UpdaterStatusRead NotConfigured { get; } = new(UpdaterStatusState.NotConfigured, null, null, null);
}

/// <summary>Port: reads the updater's status file (Infrastructure).</summary>
public interface IUpdaterStatusSource
{
    Task<UpdaterStatusRead> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// An assembly informational version <c>X.Y.Z+commit</c> split into version and (shortened) commit. The package script
/// sets it with <c>-p:Version</c> and <c>-p:SourceRevisionId</c>; local builds are <c>0.0.0-dev</c>.
/// </summary>
public sealed record AppVersionText(string Version, string? Commit)
{
    private const string DirtyMarker = "-dirty";

    public static AppVersionText Parse(string? informationalVersion)
    {
        var text = string.IsNullOrWhiteSpace(informationalVersion) ? "0.0.0-dev" : informationalVersion.Trim();
        var plus = text.IndexOf('+', StringComparison.Ordinal);
        if (plus < 0)
        {
            return new AppVersionText(text, null);
        }

        var commit = text[(plus + 1)..];
        // A full SHA (40 hex) is shortened; a "-dirty" marker (uncommitted changes) is kept.
        var dirty = commit.EndsWith(DirtyMarker, StringComparison.Ordinal);
        var sha = dirty ? commit[..^DirtyMarker.Length] : commit;
        sha = sha.Length > 12 ? sha[..12] : sha;
        return new AppVersionText(text[..plus], sha.Length == 0 ? null : sha + (dirty ? DirtyMarker : ""));
    }
}

/// <summary>Port: the version of the running application (assembly informational version <c>X.Y.Z+commit</c>).</summary>
public interface IAppVersion
{
    /// <summary>The version without build metadata, e.g. <c>1.4.0</c>; <c>0.0.0-dev</c> for local builds.</summary>
    string Version { get; }

    /// <summary>The git commit the build came from (shortened), when known.</summary>
    string? Commit { get; }
}
