using System.Globalization;
using System.Text;
using OfficeBooking.Domain.Holidays;

namespace OfficeBooking.Application.Holidays;

/// <summary>Result of parsing an import file: the days found and what was skipped (line numbers, reasons).</summary>
public sealed record HolidayImportResult(IReadOnlyList<GeneratedHoliday> Days, IReadOnlyList<string> Problems);

/// <summary>
/// Reads holidays from a file (T33, ADR-063) for countries without built-in rules:
/// <list type="bullet">
/// <item>CSV: one holiday per line, <c>date,name</c> – ISO date (<c>2027-05-01</c>), separator comma, semicolon or tab,
/// an optional header line, names may be quoted.</item>
/// <item>iCalendar (<c>.ics</c>): every <c>VEVENT</c> with an all-day <c>DTSTART</c> (a date-time uses its date) and a
/// <c>SUMMARY</c>; a multi-day event becomes one entry per day (at most <see cref="MaxEventDays"/>). Repeating events
/// (<c>RRULE</c>) are skipped – export the calendar with the dates written out.</item>
/// </list>
/// Pure text parsing – nothing is stored; the admin service adds the days that are missing.
/// </summary>
public static class HolidayImportParser
{
    /// <summary>Largest file accepted (a year of holidays is a few KB).</summary>
    public const int MaxFileBytes = 256 * 1024;

    /// <summary>Most entries read from one file.</summary>
    public const int MaxEntries = 2000;

    /// <summary>Longest multi-day event expanded.</summary>
    public const int MaxEventDays = 31;

    private const int MaxProblems = 20;

    /// <summary>Whether the content looks like iCalendar (otherwise it is read as CSV).</summary>
    public static bool IsICalendar(string content) =>
        content is not null && content.TrimStart('﻿', ' ', '\r', '\n', '\t').StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase);

    public static HolidayImportResult Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return IsICalendar(content) ? ParseICalendar(content) : ParseCsv(content);
    }

    public static HolidayImportResult ParseCsv(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var days = new List<GeneratedHoliday>();
        var problems = new List<string>();
        var lines = content.TrimStart('﻿').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r').Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var number = i + 1;
            var cut = line.IndexOfAny([',', ';', '\t']);
            var dateText = (cut < 0 ? line : line[..cut]).Trim().Trim('"');
            var name = cut < 0 ? string.Empty : Unquote(line[(cut + 1)..].Trim());
            if (!DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                // A header line ("date,name") is fine; anything else later in the file is reported.
                if (days.Count > 0 || problems.Count > 0 || !LooksLikeHeader(dateText))
                {
                    Problem(problems, $"Line {number}: '{Shorten(dateText)}' is not a date (use YYYY-MM-DD).");
                }

                continue;
            }

            Add(days, problems, date, name, $"Line {number}");
            if (days.Count >= MaxEntries)
            {
                Problem(problems, $"Only the first {MaxEntries} entries were read.");
                break;
            }
        }

        return new HolidayImportResult(days, problems);
    }

    public static HolidayImportResult ParseICalendar(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var days = new List<GeneratedHoliday>();
        var problems = new List<string>();
        Dictionary<string, (string Parameters, string Value)>? ev = null;
        var eventNumber = 0;
        foreach (var line in Unfold(content))
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                ev = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
                eventNumber++;
                continue;
            }

            if (ev is null)
            {
                continue;
            }

            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                AddEvent(ev, eventNumber, days, problems);
                ev = null;
                if (days.Count >= MaxEntries)
                {
                    Problem(problems, $"Only the first {MaxEntries} entries were read.");
                    break;
                }

                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var head = line[..colon];
            var semicolon = head.IndexOf(';', StringComparison.Ordinal);
            var property = semicolon < 0 ? head : head[..semicolon];
            var parameters = semicolon < 0 ? string.Empty : head[(semicolon + 1)..];
            ev.TryAdd(property, (parameters, line[(colon + 1)..]));
        }

        if (eventNumber == 0)
        {
            Problem(problems, "The file contains no events (VEVENT).");
        }

        return new HolidayImportResult(days, problems);
    }

    private static void AddEvent(
        Dictionary<string, (string Parameters, string Value)> ev, int number, List<GeneratedHoliday> days, List<string> problems)
    {
        var name = ev.TryGetValue("SUMMARY", out var summary) ? UnescapeText(summary.Value) : string.Empty;
        var label = string.IsNullOrWhiteSpace(name) ? $"Event {number}" : $"Event {number} ('{Shorten(name)}')";
        if (ev.ContainsKey("RRULE"))
        {
            Problem(problems, $"{label}: repeating events are not supported – skipped.");
            return;
        }

        if (!ev.TryGetValue("DTSTART", out var start) || ParseIcsDate(start.Value) is not { } first)
        {
            Problem(problems, $"{label}: no valid start date – skipped.");
            return;
        }

        // DTEND of an all-day event is exclusive; a timed event counts for its start day only.
        var last = first;
        if (ev.TryGetValue("DTEND", out var end) && IsDateOnly(end) && ParseIcsDate(end.Value) is { } endDate && endDate > first)
        {
            last = endDate.AddDays(-1);
        }

        if (last.DayNumber - first.DayNumber + 1 > MaxEventDays)
        {
            Problem(problems, $"{label}: longer than {MaxEventDays} days – skipped.");
            return;
        }

        for (var date = first; date <= last; date = date.AddDays(1))
        {
            Add(days, problems, date, name, label);
        }
    }

    private static void Add(List<GeneratedHoliday> days, List<string> problems, DateOnly date, string name, string where)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            Problem(problems, $"{where}: no name – skipped.");
            return;
        }

        if (date.Year is < HolidayRules.MinYear or > HolidayRules.MaxYear)
        {
            Problem(problems, $"{where}: {date:yyyy-MM-dd} is outside {HolidayRules.MinYear}–{HolidayRules.MaxYear} – skipped.");
            return;
        }

        if (trimmed.Length > Holiday.NameMaxLength)
        {
            trimmed = trimmed[..Holiday.NameMaxLength].TrimEnd();
        }

        days.Add(new GeneratedHoliday(date, trimmed));
    }

    /// <summary>An all-day value: <c>VALUE=DATE</c>, or a bare <c>yyyyMMdd</c> without a time part.</summary>
    private static bool IsDateOnly((string Parameters, string Value) property) =>
        (property.Parameters.Contains("VALUE=DATE", StringComparison.OrdinalIgnoreCase)
         && !property.Parameters.Contains("VALUE=DATE-TIME", StringComparison.OrdinalIgnoreCase))
        || property.Value.Trim().Length == 8;

    private static DateOnly? ParseIcsDate(string value)
    {
        var text = value.Trim();
        if (text.Length < 8)
        {
            return null;
        }

        return DateOnly.TryParseExact(text[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }

    /// <summary>RFC 5545 line unfolding: a line starting with a space or tab continues the previous one.</summary>
    private static IEnumerable<string> Unfold(string content)
    {
        var current = new StringBuilder();
        foreach (var raw in content.TrimStart('﻿').Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
            {
                current.Append(line, 1, line.Length - 1);
                continue;
            }

            if (current.Length > 0)
            {
                yield return current.ToString();
            }

            current.Clear().Append(line);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    private static string UnescapeText(string value) => value
        .Replace("\\n", " ", StringComparison.OrdinalIgnoreCase)
        .Replace("\\,", ",", StringComparison.Ordinal)
        .Replace("\\;", ";", StringComparison.Ordinal)
        .Replace("\\\\", "\\", StringComparison.Ordinal)
        .Trim();

    private static string Unquote(string value) =>
        value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal) : value;

    private static bool LooksLikeHeader(string first) =>
        first.Length > 0 && !first.Any(char.IsDigit);

    private static string Shorten(string value) => value.Length > 40 ? value[..40] + "…" : value;

    private static void Problem(List<string> problems, string message)
    {
        if (problems.Count < MaxProblems)
        {
            problems.Add(message);
        }
        else if (problems.Count == MaxProblems)
        {
            problems.Add("More problems were found – only the first ones are listed.");
        }
    }
}
