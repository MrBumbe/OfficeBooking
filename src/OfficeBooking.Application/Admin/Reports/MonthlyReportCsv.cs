using System.Globalization;
using System.Text;
using OfficeBooking.Application.Admin.Attendance;

namespace OfficeBooking.Application.Admin.Reports;

/// <summary>
/// CSV files of the monthly report (T29, ADR-055): UTF-8 with BOM, semicolon-separated, CRLF line ends – what Excel with
/// a Swedish (or other comma-decimal) locale opens directly. One header row, one record per line; values are quoted when
/// needed and cells that a spreadsheet would run as a formula are neutralised (CSV injection, SECURITY.md).
/// </summary>
public static class MonthlyReportCsv
{
    public const string ContentType = "text/csv; charset=utf-8";

    public const char Separator = ';';

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Attendance per person: one row per listed person.</summary>
    public static byte[] Attendance(MonthlyReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var attendance = report.Attendance ?? throw new InvalidOperationException("The report has no attendance part.");

        var csv = new CsvBuilder();
        csv.Row("Site", "Month", "Name", "Username", "Active", "Teams", "Booked days", "Open days", "Percent", "Level");
        var month = MonthKey(report.Month);
        foreach (var person in attendance.People)
        {
            csv.Row(
                report.SiteName,
                month,
                person.DisplayName,
                report.UsernameOf(person.UserId),
                person.IsActive ? "Yes" : "No",
                string.Join(", ", person.Teams),
                Num(person.Days),
                Num(attendance.OpenDays),
                Num(person.Percent),
                LevelName(person.Level));
        }

        return csv.ToBytes();
    }

    /// <summary>Overview per day: bookings and occupancy of every day of the month.</summary>
    public static byte[] Overview(MonthlyReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var overview = report.Overview ?? throw new InvalidOperationException("The report has no overview part.");

        var csv = new CsvBuilder();
        csv.Row("Site", "Date", "Weekday", "Open", "Bookings", "Occupied desks", "Desks", "Percent");
        foreach (var day in overview.Days)
        {
            csv.Row(
                report.SiteName,
                day.Date.ToString("yyyy-MM-dd", Inv),
                day.Date.DayOfWeek.ToString(),
                day.IsOpen ? "Yes" : "No",
                Num(day.Bookings),
                Num(day.Occupied),
                Num(day.Capacity),
                Num(day.Percent));
        }

        return csv.ToBytes();
    }

    /// <summary>"Normal", "Few" or "None".</summary>
    public static string LevelName(AttendanceLevel level) => level switch
    {
        AttendanceLevel.Few => "Few",
        AttendanceLevel.None => "None",
        _ => "Normal",
    };

    /// <summary>One cell: quoted when it holds the separator, a quote or a line break; formula starts are neutralised.</summary>
    public static string Escape(string? value)
    {
        var text = value ?? string.Empty;

        // A leading =, +, -, @ (or tab/CR) makes Excel/LibreOffice evaluate the cell; a leading apostrophe keeps it text.
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            text = "'" + text;
        }

        return text.IndexOfAny([Separator, '"', '\n', '\r']) >= 0
            ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : text;
    }

    private static string MonthKey(DateOnly month) => month.ToString("yyyy-MM", Inv);

    private static string Num(int value) => value.ToString(Inv);

    private sealed class CsvBuilder
    {
        private readonly StringBuilder text = new();

        public void Row(params string[] cells)
        {
            for (var i = 0; i < cells.Length; i++)
            {
                if (i > 0)
                {
                    text.Append(Separator);
                }

                text.Append(Escape(cells[i]));
            }

            text.Append("\r\n");
        }

        public byte[] ToBytes() => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }
}
