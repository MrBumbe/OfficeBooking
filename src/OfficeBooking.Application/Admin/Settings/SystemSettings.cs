using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Domain.Settings;

namespace OfficeBooking.Application.Admin.Settings;

/// <summary>
/// A whole-number setting stored in <c>app_settings</c> (T20, ADR-051). A missing row means the
/// <see cref="DefaultValue"/> applies, so a fresh installation needs no seed data.
/// </summary>
public sealed record IntegerSettingDefinition(string Key, int DefaultValue, int Min, int Max, string Description)
{
    /// <summary>The stored value when it is a whole number within range; otherwise <c>null</c> (caller uses the default).</summary>
    public int? Parse(string? stored) =>
        int.TryParse(stored, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= Min && value <= Max
            ? value
            : null;

    public string Format(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The settings editable on the System settings page. Retention periods are in days.</summary>
public static class SystemSettingKeys
{
    /// <summary>Rows in <c>system_logs</c> older than this are deleted.</summary>
    public static readonly IntegerSettingDefinition LogRetentionDays = new(
        "Logging:RetentionDays", 90, 1, 3650, "Days to keep system_logs rows.");

    /// <summary>Rolling log files older than this (last written) are deleted.</summary>
    public static readonly IntegerSettingDefinition LogFileRetentionDays = new(
        "Logging:FileRetentionDays", 31, 1, 3650, "Days to keep rolling log files.");

    /// <summary>Rows in <c>audit_entries</c> older than this are deleted.</summary>
    public static readonly IntegerSettingDefinition AuditRetentionDays = new(
        "Audit:RetentionDays", 730, 30, 3650, "Days to keep audit_entries rows.");

    /// <summary>Guest name/company of guest bookings that ended longer ago than this are anonymised (ADR-048, ADR-051).</summary>
    public static readonly IntegerSettingDefinition GuestDataRetentionDays = new(
        "Bookings:GuestDataRetentionDays", 90, 1, 3650, "Days after a guest booking ends before the guest's name and company are removed.");

    public static readonly IReadOnlyList<IntegerSettingDefinition> All =
        [LogRetentionDays, LogFileRetentionDays, AuditRetentionDays, GuestDataRetentionDays];
}

/// <summary>The retention periods in effect (stored value, or the default when missing/invalid).</summary>
public sealed record RetentionSettings(int LogRetentionDays, int LogFileRetentionDays, int AuditRetentionDays, int GuestDataRetentionDays)
{
    public static RetentionSettings Defaults { get; } = new(
        SystemSettingKeys.LogRetentionDays.DefaultValue,
        SystemSettingKeys.LogFileRetentionDays.DefaultValue,
        SystemSettingKeys.AuditRetentionDays.DefaultValue,
        SystemSettingKeys.GuestDataRetentionDays.DefaultValue);

    /// <summary>Reads the retention settings (one query). Invalid stored values fall back to the default.</summary>
    public static async Task<RetentionSettings> LoadAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var keys = SystemSettingKeys.All.Select(d => AppSetting.NormalizeKey(d.Key)).ToList();
        var stored = await db.AppSettings.AsNoTracking()
            .Where(s => keys.Contains(s.NormalizedKey))
            .ToDictionaryAsync(s => s.NormalizedKey, s => s.Value, cancellationToken)
            .ConfigureAwait(false);

        int Value(IntegerSettingDefinition d) =>
            d.Parse(stored.GetValueOrDefault(AppSetting.NormalizeKey(d.Key))) ?? d.DefaultValue;

        return new RetentionSettings(
            Value(SystemSettingKeys.LogRetentionDays),
            Value(SystemSettingKeys.LogFileRetentionDays),
            Value(SystemSettingKeys.AuditRetentionDays),
            Value(SystemSettingKeys.GuestDataRetentionDays));
    }
}
