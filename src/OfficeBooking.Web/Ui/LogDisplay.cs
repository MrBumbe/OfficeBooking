using System.Globalization;
using OfficeBooking.Application.Admin.Logs;

namespace OfficeBooking.Web.Ui;

/// <summary>Formatting for the System Logs portal (T18). Log times are shown in UTC (entries span sites and time zones).</summary>
public static class LogDisplay
{
    /// <summary>"2026-11-26 14:03:07" (UTC).</summary>
    public static string FormatTimestamp(DateTimeOffset timestamp) =>
        timestamp.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>"2026-11-26 14:03:07.123 UTC" (detail page).</summary>
    public static string FormatTimestampPrecise(DateTimeOffset timestamp) =>
        timestamp.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " UTC";

    /// <summary>CSS class of the level badge (<c>ob-level-*</c> in site.css).</summary>
    public static string LevelClass(string level) => level switch
    {
        SystemLogLevels.Critical => "ob-level ob-level-critical",
        SystemLogLevels.Error => "ob-level ob-level-error",
        SystemLogLevels.Warning => "ob-level ob-level-warning",
        SystemLogLevels.Information => "ob-level ob-level-info",
        _ => "ob-level ob-level-debug",
    };

    /// <summary>Short level label for the list badge.</summary>
    public static string LevelLabel(string level) => level switch
    {
        SystemLogLevels.Information => "Info",
        _ => level,
    };
}
