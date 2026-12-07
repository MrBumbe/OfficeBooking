using System.Globalization;
using System.Text;
using Serilog.Core;
using Serilog.Events;

namespace OfficeBooking.Web.Logging;

/// <summary>
/// Escapes control characters (CR, LF, TAB, NUL, ...) in string property values before any sink sees the event, so a
/// value supplied by a client (demo-login username, request path, search text) cannot start a fake line in the text log
/// (log forging, PT-010). <c>\r</c> becomes the two characters <c>\r</c>, other control characters <c>\uXXXX</c>.
/// Runs last among the configured enrichers; message templates themselves are constants in code.
/// </summary>
public sealed class ControlCharacterEscapingEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        List<LogEventProperty>? changed = null;
        foreach (var (name, value) in logEvent.Properties)
        {
            if (value is ScalarValue { Value: string text } && NeedsEscaping(text))
            {
                (changed ??= []).Add(new LogEventProperty(name, new ScalarValue(Escape(text))));
            }
        }

        if (changed is not null)
        {
            foreach (var property in changed)
            {
                logEvent.AddOrUpdateProperty(property);
            }
        }
    }

    public static bool NeedsEscaping(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var c in text)
        {
            if (IsEscaped(c))
            {
                return true;
            }
        }

        return false;
    }

    public static string Escape(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!NeedsEscaping(text))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            _ = c switch
            {
                '\r' => builder.Append("\\r"),
                '\n' => builder.Append("\\n"),
                '\t' => builder.Append("\\t"),
                _ when IsEscaped(c) => builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)),
                _ => builder.Append(c),
            };
        }

        return builder.ToString();
    }

    // C0/C1 controls (incl. NEL) plus the Unicode line and paragraph separators (some viewers break lines on them).
    private static bool IsEscaped(char c) => char.IsControl(c) || c is LineSeparator or ParagraphSeparator;

    private const char LineSeparator = (char)0x2028;
    private const char ParagraphSeparator = (char)0x2029;
}
