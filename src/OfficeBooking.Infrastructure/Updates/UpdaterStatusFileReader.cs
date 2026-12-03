using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin.Updates;

namespace OfficeBooking.Infrastructure.Updates;

/// <summary>Where the server updater's status file is (T35e).</summary>
public sealed class UpdaterStatusOptions
{
    public const string SectionName = "Updater";

    /// <summary>
    /// Absolute path of <c>update-status.json</c>. Default on a server: next to the server settings file
    /// (<c>&lt;InstallRoot&gt;\config\update-status.json</c>, set by the composition root); empty = not configured.
    /// </summary>
    public string? StatusFile { get; set; }
}

/// <summary>
/// Reads <c>update-status.json</c>, written by <c>deploy/Update-OfficeBooking.ps1</c> (schema version 1). The file is
/// small and read on demand (System settings page only) – no cache, so a run shows up immediately.
/// </summary>
public sealed class UpdaterStatusFileReader(IOptions<UpdaterStatusOptions> options) : IUpdaterStatusSource
{
    /// <summary>The updater writes a few hundred bytes; anything much larger is not its file.</summary>
    public const int MaxBytes = 64 * 1024;

    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<UpdaterStatusRead> ReadAsync(CancellationToken cancellationToken = default)
    {
        var path = options.Value.StatusFile;
        if (string.IsNullOrWhiteSpace(path))
        {
            return UpdaterStatusRead.NotConfigured;
        }

        try
        {
            if (!File.Exists(path))
            {
                return new UpdaterStatusRead(UpdaterStatusState.Missing, null, path, null);
            }

            // The updater replaces the file in one move; FileShare.Delete keeps that possible while we read.
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxBytes)
            {
                return Unreadable(path, $"The file is larger than {MaxBytes / 1024} KB.");
            }

            var file = await JsonSerializer.DeserializeAsync<StatusFile>(stream, Json, cancellationToken).ConfigureAwait(false);
            return file is null ? Unreadable(path, "The file is empty.") : Convert(file, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Unreadable(path, ex.Message);
        }
    }

    private static UpdaterStatusRead Convert(StatusFile file, string path)
    {
        if (file.SchemaVersion != SchemaVersion)
        {
            return Unreadable(path, string.Create(CultureInfo.InvariantCulture,
                $"Unknown schema version {file.SchemaVersion} (this version of the app reads {SchemaVersion}) – the app and the updater do not match."));
        }

        if (file.Written is not { } written)
        {
            return Unreadable(path, "The file has no 'written' time.");
        }

        var lastRun = file.LastRun is { Result: { Length: > 0 } result } run
            ? new UpdaterRun(run.Time, result, Blank(run.From), Blank(run.Target), Blank(run.Message), Blank(run.Log))
            : null;
        var latest = file.LatestRelease is { Version: { Length: > 0 } version } release
            ? new UpdaterLatestRelease(version, release.CheckedAt, SafeUrl(release.Url))
            : null;
        var blocked = file.Blocked is { Target: { Length: > 0 } target } block
            ? new UpdaterBlock(target, Blank(block.Result) ?? UpdaterRun.RolledBack)
            : null;
        var status = new UpdaterStatus(written, Blank(file.InstalledVersion), Blank(file.AutomaticUpdates), Blank(file.ScheduleTime), lastRun, latest, blocked);
        return new UpdaterStatusRead(UpdaterStatusState.Available, status, path, null);
    }

    /// <summary>Only https links are rendered (the page shows them as links).</summary>
    private static string? SafeUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : null;

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static UpdaterStatusRead Unreadable(string path, string problem) => new(UpdaterStatusState.Unreadable, null, path, problem);

    private sealed class StatusFile
    {
        public int SchemaVersion { get; set; }

        public DateTimeOffset? Written { get; set; }

        public string? InstalledVersion { get; set; }

        public string? AutomaticUpdates { get; set; }

        public string? ScheduleTime { get; set; }

        public RunDto? LastRun { get; set; }

        public LatestDto? LatestRelease { get; set; }

        public BlockDto? Blocked { get; set; }
    }

    private sealed class RunDto
    {
        public DateTimeOffset? Time { get; set; }

        public string? Result { get; set; }

        public string? From { get; set; }

        public string? Target { get; set; }

        public string? Message { get; set; }

        public string? Log { get; set; }
    }

    private sealed class LatestDto
    {
        public string? Version { get; set; }

        public DateTimeOffset? CheckedAt { get; set; }

        public string? Url { get; set; }
    }

    private sealed class BlockDto
    {
        public string? Target { get; set; }

        public string? Result { get; set; }
    }
}

/// <summary>
/// The running version from the assembly informational version (<c>X.Y.Z+commit</c>, set by the package script with
/// <c>-p:Version</c> and <c>-p:SourceRevisionId</c>; every project of the solution is built with the same values).
/// </summary>
public sealed class AssemblyAppVersion : IAppVersion
{
    public AssemblyAppVersion()
        : this(typeof(AssemblyAppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion)
    {
    }

    public AssemblyAppVersion(string? informationalVersion)
    {
        var parsed = AppVersionText.Parse(informationalVersion);
        Version = parsed.Version;
        Commit = parsed.Commit;
    }

    public string Version { get; }

    public string? Commit { get; }
}
