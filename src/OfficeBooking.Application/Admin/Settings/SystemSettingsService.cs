using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Maintenance;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Settings;

namespace OfficeBooking.Application.Admin.Settings;

/// <summary>
/// System settings page (T20, ADR-051): retention periods stored in <c>app_settings</c>, editable by Global Admins only,
/// plus a manual retention cleanup run. Changes are tracked EF changes (audited as <c>AppSetting</c>).
/// </summary>
public interface ISystemSettingsService
{
    Task<AdminResult<SystemSettingsDetails>> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves all values. <paramref name="versionStamp"/> is <see cref="SystemSettingsDetails.VersionStamp"/> of the
    /// rendered form; any setting changed by someone else since then is a <see cref="AdminOutcome.Conflict"/>.
    /// </summary>
    Task<AdminResult> SaveAsync(SystemSettingsInput input, string? versionStamp, CancellationToken cancellationToken = default);

    /// <summary>Runs the retention cleanup now. <c>null</c> value = a cleanup was already running.</summary>
    Task<AdminResult<RetentionCleanupResult?>> RunCleanupAsync(CancellationToken cancellationToken = default);
}

/// <summary>Form values (days). <c>null</c> = missing.</summary>
public sealed class SystemSettingsInput
{
    public int? LogRetentionDays { get; set; }

    public int? LogFileRetentionDays { get; set; }

    public int? AuditRetentionDays { get; set; }

    public int? GuestDataRetentionDays { get; set; }

    internal int? ValueOf(IntegerSettingDefinition definition) => definition switch
    {
        _ when definition == SystemSettingKeys.LogRetentionDays => LogRetentionDays,
        _ when definition == SystemSettingKeys.LogFileRetentionDays => LogFileRetentionDays,
        _ when definition == SystemSettingKeys.AuditRetentionDays => AuditRetentionDays,
        _ when definition == SystemSettingKeys.GuestDataRetentionDays => GuestDataRetentionDays,
        _ => throw new ArgumentOutOfRangeException(nameof(definition), definition.Key, "Unknown setting."),
    };

    /// <summary>Name of the input property for <paramref name="definition"/> (form field / error key).</summary>
    public static string FieldOf(IntegerSettingDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition switch
        {
            _ when definition == SystemSettingKeys.LogRetentionDays => nameof(LogRetentionDays),
            _ when definition == SystemSettingKeys.LogFileRetentionDays => nameof(LogFileRetentionDays),
            _ when definition == SystemSettingKeys.AuditRetentionDays => nameof(AuditRetentionDays),
            _ => nameof(GuestDataRetentionDays),
        };
    }
}

/// <summary>Current values of the editable settings.</summary>
public sealed record SystemSettingsDetails(RetentionSettings Retention, IReadOnlyList<SystemSettingInfo> Settings, string VersionStamp);

/// <summary>One setting: whether a row is stored, and who changed it last.</summary>
public sealed record SystemSettingInfo(
    IntegerSettingDefinition Definition, int Value, bool IsStored, DateTimeOffset? ModifiedAt, string? ModifiedBy);

/// <inheritdoc cref="ISystemSettingsService"/>
public sealed partial class SystemSettingsService(
    IAppDbContext db,
    IAccessScope scope,
    IClock clock,
    ICurrentActor actor,
    IRetentionCleanupService cleanup,
    ILogger<SystemSettingsService> logger) : ISystemSettingsService
{
    private const string Module = "Admin";

    public async Task<AdminResult<SystemSettingsDetails>> GetAsync(CancellationToken cancellationToken = default)
    {
        if (!scope.IsGlobalAdmin)
        {
            LogForbidden("ViewSystemSettings");
            return AdminResult<SystemSettingsDetails>.From(AdminResult.Forbidden());
        }

        var rows = await LoadRowsAsync(cancellationToken).ConfigureAwait(false);
        var settings = SystemSettingKeys.All
            .Select(d =>
            {
                var row = rows.GetValueOrDefault(AppSetting.NormalizeKey(d.Key));
                return new SystemSettingInfo(d, d.Parse(row?.Value) ?? d.DefaultValue, row is not null, row?.ModifiedAt, row?.ModifiedBy);
            })
            .ToList();
        var retention = new RetentionSettings(settings[0].Value, settings[1].Value, settings[2].Value, settings[3].Value);
        return AdminResult<SystemSettingsDetails>.Ok(new SystemSettingsDetails(retention, settings, VersionStamp(rows)));
    }

    public async Task<AdminResult> SaveAsync(SystemSettingsInput input, string? versionStamp, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        const string action = "SaveSystemSettings";
        using var _ = logger.BeginOperation(Module, action);

        if (!scope.IsGlobalAdmin)
        {
            LogForbidden(action);
            return AdminResult.Forbidden();
        }

        foreach (var definition in SystemSettingKeys.All)
        {
            var value = input.ValueOf(definition);
            if (value is null || value < definition.Min || value > definition.Max)
            {
                var field = SystemSettingsInput.FieldOf(definition);
                LogInvalid(field);
                return AdminResult.Invalid(field, $"Enter a whole number of days between {definition.Min} and {definition.Max}.");
            }
        }

        var rows = await LoadRowsAsync(cancellationToken).ConfigureAwait(false);
        if (!string.Equals(VersionStamp(rows), versionStamp ?? string.Empty, StringComparison.Ordinal))
        {
            LogConflict();
            return AdminResult.Conflict();
        }

        var now = clock.UtcNow;
        var changed = new List<string>();
        foreach (var definition in SystemSettingKeys.All)
        {
            var value = definition.Format(input.ValueOf(definition)!.Value);
            if (rows.GetValueOrDefault(AppSetting.NormalizeKey(definition.Key)) is { } row)
            {
                if (row.Value != value)
                {
                    row.SetValue(value, now, actor.Name);
                    changed.Add(definition.Key);
                }
            }
            else if (value != definition.Format(definition.DefaultValue))
            {
                // No row and still the default: nothing to store (the page keeps saying "the default applies").
                db.AppSettings.Add(AppSetting.Create(definition.Key, value, definition.Description, now, actor.Name));
                changed.Add(definition.Key);
            }
        }

        if (changed.Count == 0)
        {
            return AdminResult.Ok();
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException or UniqueConstraintViolationException)
        {
            // Changed or created by someone else between load and save.
            LogConflict();
            return AdminResult.Conflict();
        }

        LogSaved(string.Join(", ", changed));
        return AdminResult.Ok();
    }

    public async Task<AdminResult<RetentionCleanupResult?>> RunCleanupAsync(CancellationToken cancellationToken = default)
    {
        const string action = "RunRetentionCleanup";
        using var _ = logger.BeginOperation(Module, action);

        if (!scope.IsGlobalAdmin)
        {
            LogForbidden(action);
            return AdminResult<RetentionCleanupResult?>.From(AdminResult.Forbidden());
        }

        LogManualRun();
        var result = await cleanup.RunAsync(cancellationToken).ConfigureAwait(false);
        return AdminResult<RetentionCleanupResult?>.Ok(result);
    }

    /// <summary>Tracked rows of the editable settings by normalized key; each row's version is set as its original.</summary>
    private async Task<Dictionary<string, AppSetting>> LoadRowsAsync(CancellationToken cancellationToken)
    {
        var keys = SystemSettingKeys.All.Select(d => AppSetting.NormalizeKey(d.Key)).ToList();
        return await db.AppSettings
            .Where(s => keys.Contains(s.NormalizedKey))
            .ToDictionaryAsync(s => s.NormalizedKey, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Row versions of all editable settings ("-" = no row) – a change of any of them invalidates the form.</summary>
    private string VersionStamp(Dictionary<string, AppSetting> rows) => string.Join(
        '.',
        SystemSettingKeys.All.Select(d => rows.GetValueOrDefault(AppSetting.NormalizeKey(d.Key)) is { } row
            ? RowVersions.Get(db.AppSettings.Entry(row))
            : "-"));

    [LoggerMessage(Level = LogLevel.Information, Message = "System settings saved: {ChangedKeys}")]
    private partial void LogSaved(string changedKeys);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention cleanup started manually")]
    private partial void LogManualRun();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forbidden: {Action} requires the Global Admin role")]
    private partial void LogForbidden(string action);

    [LoggerMessage(Level = LogLevel.Warning, Message = "System settings rejected: invalid {Field}")]
    private partial void LogInvalid(string field);

    [LoggerMessage(Level = LogLevel.Warning, Message = "System settings not saved: changed by someone else meanwhile")]
    private partial void LogConflict();
}
