using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Settings;

namespace OfficeBooking.Application.Admin.Updates;

/// <summary>
/// The Global Admin switch for automatic updates (T35f, ADR-065): a row in <c>app_settings</c> that the server updater
/// reads with its migration account before an unattended install. A missing row means "on" (the server policy decides);
/// any stored value other than <c>true</c> pauses automatic installs. The updater (<c>Update-OfficeBooking.ps1</c>,
/// <c>Get-AppSwitchAllows</c>) uses the same rule and the same <see cref="NormalizedKey"/> – keep them in sync.
/// </summary>
public static class AutomaticUpdateSetting
{
    public const string Key = "Updates:AutomaticInstalls";

    /// <summary>What the updater queries (<c>app_settings.normalized_key</c>).</summary>
    public const string NormalizedKey = "UPDATES:AUTOMATICINSTALLS";

    public const string Description = "Automatic installs by the server updater: true = allowed within the server policy, false = paused by a Global Admin.";

    public const string On = "true";
    public const string Off = "false";

    /// <summary><c>true</c> when automatic installs are allowed by the app: no row, or the value <c>true</c>.</summary>
    public static bool Allows(string? stored) =>
        stored is null || string.Equals(stored.Trim(), On, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What the server allows unattended (the ceiling), as far as the app knows from the updater's status file.</summary>
public enum ServerUpdatePermission
{
    /// <summary>No readable status file: the app cannot tell (development, updater not set up, unreadable file).</summary>
    Unknown,

    /// <summary>A scheduled task exists and the server policy installs releases (<c>MinorAndPatch</c>, <c>PatchOnly</c>).</summary>
    Allowed,

    /// <summary>The server policy is <c>CheckOnly</c> or <c>Off</c>: nothing is installed unattended.</summary>
    TurnedOff,

    /// <summary>No scheduled task: the updater only runs when an administrator starts it.</summary>
    NotScheduled,
}

/// <summary>The switch on System settings.</summary>
/// <param name="Enabled">The app allows automatic installs (stored value, or the default "on").</param>
/// <param name="IsStored">A row exists (someone has used the switch).</param>
/// <param name="ModifiedAt">When the switch was last changed.</param>
/// <param name="ModifiedBy">Who changed it last.</param>
/// <param name="VersionStamp">Row version the form was rendered from ("-" = no row).</param>
/// <param name="Server">What the server allows.</param>
public sealed record AutomaticUpdateSwitchDetails(
    bool Enabled,
    bool IsStored,
    DateTimeOffset? ModifiedAt,
    string? ModifiedBy,
    string VersionStamp,
    ServerUpdatePermission Server)
{
    /// <summary>The switch can be turned on only when the server does not forbid automatic installs.</summary>
    public bool CanEnable => Server is ServerUpdatePermission.Allowed or ServerUpdatePermission.Unknown;

    /// <summary>Releases are installed automatically: the server allows it and the switch is on.</summary>
    public bool InstallsAutomatically => Enabled && Server == ServerUpdatePermission.Allowed;
}

/// <summary>
/// Reads and sets the Global Admin switch for automatic updates (T35f, ADR-065). It can only pause automatic installs
/// within the server's policy, never allow more than the server does; turning it on is refused while the server forbids
/// automatic installs. Changes are tracked EF changes (audited as <c>AppSetting</c>).
/// </summary>
public interface IAutomaticUpdateSwitchService
{
    Task<AdminResult<AutomaticUpdateSwitchDetails>> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Turns automatic installs on or off. <paramref name="versionStamp"/> is <see cref="AutomaticUpdateSwitchDetails.VersionStamp"/>
    /// of the rendered form; a change by someone else since then is a <see cref="AdminOutcome.Conflict"/>.
    /// </summary>
    Task<AdminResult> SetAsync(bool enabled, string? versionStamp, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IAutomaticUpdateSwitchService"/>
public sealed partial class AutomaticUpdateSwitchService(
    IAppDbContext db,
    IAccessScope scope,
    IUpdaterStatusSource source,
    IClock clock,
    ICurrentActor actor,
    ILogger<AutomaticUpdateSwitchService> logger) : IAutomaticUpdateSwitchService
{
    private const string Module = "Admin";

    public async Task<AdminResult<AutomaticUpdateSwitchDetails>> GetAsync(CancellationToken cancellationToken = default)
    {
        if (!scope.IsGlobalAdmin)
        {
            LogForbidden("ViewAutomaticUpdates");
            return AdminResult<AutomaticUpdateSwitchDetails>.From(AdminResult.Forbidden());
        }

        var row = await LoadRowAsync(cancellationToken).ConfigureAwait(false);
        var server = ServerPermission(await source.ReadAsync(cancellationToken).ConfigureAwait(false));
        return AdminResult<AutomaticUpdateSwitchDetails>.Ok(new AutomaticUpdateSwitchDetails(
            AutomaticUpdateSetting.Allows(row?.Value), row is not null, row?.ModifiedAt, row?.ModifiedBy, VersionStamp(row), server));
    }

    public async Task<AdminResult> SetAsync(bool enabled, string? versionStamp, CancellationToken cancellationToken = default)
    {
        const string action = "SetAutomaticUpdates";
        using var _ = logger.BeginOperation(Module, action);

        if (!scope.IsGlobalAdmin)
        {
            LogForbidden(action);
            return AdminResult.Forbidden();
        }

        if (enabled)
        {
            var server = ServerPermission(await source.ReadAsync(cancellationToken).ConfigureAwait(false));
            if (server is ServerUpdatePermission.TurnedOff or ServerUpdatePermission.NotScheduled)
            {
                LogRefusedByServer(server);
                return AdminResult.Invalid(
                    "Enabled", "Automatic updates are turned off on the server – run the updater on the server to change that.");
            }
        }

        var row = await LoadRowAsync(cancellationToken).ConfigureAwait(false);
        if (!string.Equals(VersionStamp(row), versionStamp ?? string.Empty, StringComparison.Ordinal))
        {
            LogConflict();
            return AdminResult.Conflict();
        }

        var value = enabled ? AutomaticUpdateSetting.On : AutomaticUpdateSetting.Off;
        var now = clock.UtcNow;
        if (row is null)
        {
            if (enabled)
            {
                // No row means "on" already: nothing to store.
                return AdminResult.Ok();
            }

            db.AppSettings.Add(AppSetting.Create(AutomaticUpdateSetting.Key, value, AutomaticUpdateSetting.Description, now, actor.Name));
        }
        else if (row.Value == value)
        {
            return AdminResult.Ok();
        }
        else
        {
            row.SetValue(value, now, actor.Name);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException or UniqueConstraintViolationException)
        {
            LogConflict();
            return AdminResult.Conflict();
        }

        LogChanged(enabled ? "on" : "paused");
        return AdminResult.Ok();
    }

    /// <summary>The server's ceiling from the status file the updater writes (T35e).</summary>
    public static ServerUpdatePermission ServerPermission(UpdaterStatusRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (read is not { State: UpdaterStatusState.Available, Status: { } status })
        {
            return ServerUpdatePermission.Unknown;
        }

        // The updater writes MinorAndPatch when nothing is set; an unknown value is treated as "no installs".
        if (status.AutomaticUpdates is not ("MinorAndPatch" or "PatchOnly" or null))
        {
            return ServerUpdatePermission.TurnedOff;
        }

        return status.ScheduleTime is null ? ServerUpdatePermission.NotScheduled : ServerUpdatePermission.Allowed;
    }

    private Task<AppSetting?> LoadRowAsync(CancellationToken cancellationToken) =>
        db.AppSettings.FirstOrDefaultAsync(s => s.NormalizedKey == AutomaticUpdateSetting.NormalizedKey, cancellationToken);

    private string VersionStamp(AppSetting? row) => row is null ? "-" : RowVersions.Get(db.AppSettings.Entry(row));

    [LoggerMessage(Level = LogLevel.Information, Message = "Automatic updates switched {State} by a Global Admin")]
    private partial void LogChanged(string state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forbidden: {Action} requires the Global Admin role")]
    private partial void LogForbidden(string action);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Automatic updates not turned on: the server does not allow them ({Server})")]
    private partial void LogRefusedByServer(ServerUpdatePermission server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Automatic updates switch not saved: changed by someone else meanwhile")]
    private partial void LogConflict();
}
