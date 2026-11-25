using System.Globalization;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Domain.Logging;
using Serilog.Events;
using Serilog.Formatting.Display;
using Serilog.Formatting.Json;

namespace OfficeBooking.Infrastructure.Logging;

/// <summary>
/// Maps a Serilog <see cref="LogEvent"/> to a <see cref="SystemLog"/> row (provider-neutral part of the sink, ADR-019 §7).
/// Well-known properties (<see cref="LogProperties"/>) get their own columns; the rest is serialized to JSON.
/// </summary>
internal static class SystemLogEventMapper
{
    private static readonly JsonValueFormatter JsonFormatter = new(typeTagName: null);

    /// <summary>Like the file sink: strings without quotes (<c>l</c>), structured values as JSON (<c>j</c>).</summary>
    private static readonly MessageTemplateTextFormatter MessageFormatter = new("{Message:lj}", CultureInfo.InvariantCulture);

    private static readonly HashSet<string> ColumnProperties = new(StringComparer.Ordinal)
    {
        LogProperties.CorrelationId,
        LogProperties.Username,
        LogProperties.SiteId,
        LogProperties.Module,
        LogProperties.Action,
        LogProperties.RequestPath,
    };

    public static SystemLog Map(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        var exception = logEvent.Exception;
        return new SystemLog
        {
            Timestamp = logEvent.Timestamp.ToUniversalTime(),
            Level = LevelName(logEvent.Level),
            Message = RenderMessage(logEvent),
            MessageTemplate = logEvent.MessageTemplate.Text,
            Module = Truncate(GetString(logEvent, LogProperties.Module), SystemLog.ModuleMaxLength),
            Action = Truncate(GetString(logEvent, LogProperties.Action), SystemLog.ActionMaxLength),
            Username = Truncate(GetString(logEvent, LogProperties.Username), SystemLog.UsernameMaxLength),
            SiteId = GetGuid(logEvent, LogProperties.SiteId),
            CorrelationId = Truncate(GetString(logEvent, LogProperties.CorrelationId), SystemLog.CorrelationIdMaxLength),
            RequestPath = Truncate(GetString(logEvent, LogProperties.RequestPath), SystemLog.RequestPathMaxLength),
            Exception = exception is null ? null : exception.GetType().FullName + ": " + exception.Message,
            StackTrace = exception?.ToString(),
            Properties = SerializeRemainingProperties(logEvent),
        };
    }

    /// <summary>Level names as in the requirements / Microsoft.Extensions.Logging (Critical, not Fatal).</summary>
    public static string LevelName(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => "Trace",
        LogEventLevel.Debug => "Debug",
        LogEventLevel.Information => "Information",
        LogEventLevel.Warning => "Warning",
        LogEventLevel.Error => "Error",
        LogEventLevel.Fatal => "Critical",
        _ => level.ToString(),
    };

    private static string RenderMessage(LogEvent logEvent)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        MessageFormatter.Format(logEvent, writer);
        return writer.ToString();
    }

    private static string? GetString(LogEvent logEvent, string name) =>
        logEvent.Properties.TryGetValue(name, out var value) ? ScalarText(value) : null;

    private static Guid? GetGuid(LogEvent logEvent, string name)
    {
        if (!logEvent.Properties.TryGetValue(name, out var value) || value is not ScalarValue scalar)
        {
            return null;
        }

        return scalar.Value switch
        {
            Guid guid => guid,
            string text when Guid.TryParse(text, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    private static string? ScalarText(LogEventPropertyValue value) => value switch
    {
        ScalarValue { Value: null } => null,
        ScalarValue { Value: string text } => text,
        ScalarValue scalar => Convert.ToString(scalar.Value, CultureInfo.InvariantCulture),
        _ => value.ToString(format: null, CultureInfo.InvariantCulture),
    };

    private static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];

    private static string? SerializeRemainingProperties(LogEvent logEvent)
    {
        var remaining = logEvent.Properties.Where(p => !ColumnProperties.Contains(p.Key)).ToList();
        if (remaining.Count == 0)
        {
            return null;
        }

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        writer.Write('{');
        var first = true;
        foreach (var (name, value) in remaining)
        {
            if (!first)
            {
                writer.Write(',');
            }

            first = false;
            JsonValueFormatter.WriteQuotedJsonString(name, writer);
            writer.Write(':');
            JsonFormatter.Format(value, writer);
        }

        writer.Write('}');
        return writer.ToString();
    }
}
