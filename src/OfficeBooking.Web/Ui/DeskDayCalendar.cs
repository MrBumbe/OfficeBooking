using System.Globalization;
using OfficeBooking.Application.Bookings;

namespace OfficeBooking.Web.Ui;

/// <summary>
/// Calendar layout of the multi-day picker (T32): the days of <see cref="DeskDays"/> placed in fixed weekday columns, one
/// row per ISO week, from the week of the first day to the week of the last day. Days outside the window (before today,
/// after the last bookable day) are placeholder cells so every day sits under its weekday. Weekend columns are only shown
/// when the window contains a weekend day (the policy allows weekends). Rendered by <c>_DeskDays</c> on the server and by
/// booking.js from <c>?handler=DeskDays</c>, so both look the same.
/// </summary>
public sealed record DeskDayCalendar(
    string Title, IReadOnlyList<string> Weekdays, IReadOnlyList<DeskDayCalendarWeek> Weeks, IReadOnlyList<DeskDayLegendItem> Legend)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static DeskDayCalendar Build(DeskDays days)
    {
        ArgumentNullException.ThrowIfNull(days);
        if (days.Days.Count == 0)
        {
            return new DeskDayCalendar(string.Empty, [], [], []);
        }

        var byDate = days.Days.ToDictionary(d => d.Date);
        var first = days.Days.Min(d => d.Date);
        var last = days.Days.Max(d => d.Date);
        var weekends = days.Days.Any(d => IsWeekend(d.Date));
        var columns = weekends ? 7 : 5;

        var weeks = new List<DeskDayCalendarWeek>();
        for (var monday = first.AddDays(-DaysSinceMonday(first)); monday <= last; monday = monday.AddDays(7))
        {
            var cells = new List<DeskDayCalendarCell>(columns);
            for (var i = 0; i < columns; i++)
            {
                var date = monday.AddDays(i);
                cells.Add(Cell(date, byDate.GetValueOrDefault(date), days.Request.Date));
            }

            weeks.Add(new DeskDayCalendarWeek(ISOWeek.GetWeekOfYear(monday.ToDateTime(TimeOnly.MinValue)), cells));
        }

        string[] names = ["Mo", "Tu", "We", "Th", "Fr", "Sa", "Su"];
        var shown = weeks.SelectMany(w => w.Cells).Select(c => c.Kind).ToHashSet();
        DeskDayLegendItem[] legend =
        [
            .. LegendOrder.Where(shown.Contains).Select(k => new DeskDayLegendItem(CssName(k), Icon(k)!, LegendText(k))),
            new("selected", "bi-check-lg", "Selected"),
        ];
        return new DeskDayCalendar(FormatTitle(first, last), names[..columns], weeks, legend);
    }

    private static readonly DeskDayKind[] LegendOrder =
        [DeskDayKind.Holiday, DeskDayKind.Booked, DeskDayKind.Mine, DeskDayKind.OwnElsewhere, DeskDayKind.Closed];

    private static string LegendText(DeskDayKind kind) => kind switch
    {
        DeskDayKind.Booked => "Booked",
        DeskDayKind.Mine => "Already yours",
        DeskDayKind.OwnElsewhere => "You have another desk",
        DeskDayKind.Holiday => "Holiday – confirm to book",
        _ => "Closed",
    };

    /// <summary>"December 2026", "December 2026 – January 2027".</summary>
    private static string FormatTitle(DateOnly first, DateOnly last) =>
        first.Year == last.Year && first.Month == last.Month
            ? first.ToString("MMMM yyyy", Inv)
            : $"{first.ToString("MMMM yyyy", Inv)} – {last.ToString("MMMM yyyy", Inv)}";

    private static DeskDayCalendarCell Cell(DateOnly date, DeskDay? day, DateOnly requested)
    {
        // The month name on the 1st makes a month change visible inside the grid.
        var text = date.Day == 1 ? date.ToString("d MMM", Inv) : date.Day.ToString(Inv);
        var iso = date.ToString("yyyy-MM-dd", Inv);
        if (day is null)
        {
            return new DeskDayCalendarCell(iso, text, BookingDisplay.FormatDay(date), DeskDayKind.Outside, null, null, false, false);
        }

        // A holiday (T33) on a free day gets its own look but stays selectable; on other days the status wins and the
        // holiday is named in the note.
        var kind = day.Status switch
        {
            DeskDayStatus.Booked => DeskDayKind.Booked,
            DeskDayStatus.Mine => DeskDayKind.Mine,
            DeskDayStatus.Closed => DeskDayKind.Closed,
            _ when day.Holiday is not null => DeskDayKind.Holiday,
            _ => day.OwnDeskCode is not null ? DeskDayKind.OwnElsewhere : DeskDayKind.Free,
        };
        var note = DayNote(day);
        var label = note is null ? BookingDisplay.FormatDay(date) : $"{BookingDisplay.FormatDay(date)} – {note}";
        return new DeskDayCalendarCell(iso, text, label, kind, Icon(kind), note, day.OwnDeskCode is not null,
            day.IsFree && date == requested)
        {
            Holiday = day.Holiday,
        };
    }

    /// <summary>Why a day cannot be picked, or a hint about the user's own booking that day; the holiday name first (T33).</summary>
    public static string? DayNote(DeskDay day)
    {
        ArgumentNullException.ThrowIfNull(day);
        var status = day.Status switch
        {
            DeskDayStatus.Booked => "Booked",
            DeskDayStatus.Mine => "Already yours",
            DeskDayStatus.Closed => day.Note,
            _ => day.OwnDeskCode is { } code ? $"You have desk {code} then" : null,
        };
        return day.Holiday is { } holiday
            ? status is null ? $"{holiday} (holiday)" : $"{holiday} (holiday) – {status}"
            : status;
    }

    /// <summary>Bootstrap Icons class per status – every status has its own shape, not only its own colour.</summary>
    public static string? Icon(DeskDayKind kind) => kind switch
    {
        DeskDayKind.Booked => "bi-person-fill-x",
        DeskDayKind.Mine => "bi-person-fill-check",
        DeskDayKind.Closed => "bi-lock-fill",
        DeskDayKind.OwnElsewhere => "bi-person",
        DeskDayKind.Holiday => "bi-flag-fill",
        _ => null,
    };

    /// <summary>CSS modifier of a cell (<c>ob-day-{kind}</c>).</summary>
    public static string CssName(DeskDayKind kind) => kind switch
    {
        DeskDayKind.Booked => "booked",
        DeskDayKind.Mine => "mine",
        DeskDayKind.Closed => "closed",
        DeskDayKind.OwnElsewhere => "own",
        DeskDayKind.Outside => "outside",
        DeskDayKind.Holiday => "holiday",
        _ => "free",
    };

    private static bool IsWeekend(DateOnly date) => date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    private static int DaysSinceMonday(DateOnly date) => ((int)date.DayOfWeek + 6) % 7;
}

/// <summary>A legend entry: the same icon and cell style as in the grid. Only statuses that occur are listed.</summary>
public sealed record DeskDayLegendItem(string Css, string Icon, string Text);

/// <summary>One row of the calendar: ISO week number + one cell per weekday column.</summary>
public sealed record DeskDayCalendarWeek(int Number, IReadOnlyList<DeskDayCalendarCell> Cells);

/// <summary>
/// One day of the calendar. <c>Text</c> is the visible "9" / "1 Jan", <c>Label</c> the full accessible text
/// ("Wed 9 Dec – Booked"). <c>Own</c>: the user has another desk that day (free days only matter). <c>Selected</c>: the day
/// of the booking dialog, picked from the start.
/// </summary>
public sealed record DeskDayCalendarCell(
    string Date, string Text, string Label, DeskDayKind Kind, string? Icon, string? Note, bool Own, bool Selected)
{
    public bool IsDay => Kind != DeskDayKind.Outside;

    /// <summary>CSS modifier (<c>ob-day-{css}</c>).</summary>
    public string Css => DeskDayCalendar.CssName(Kind);

    /// <summary>The day can be picked: free, also on a holiday (which then needs a confirmation, T33).</summary>
    public bool IsFree => Kind is DeskDayKind.Free or DeskDayKind.OwnElsewhere or DeskDayKind.Holiday;

    /// <summary>Name of the public holiday or closure day (T33), or <c>null</c>.</summary>
    public string? Holiday { get; init; }
}

/// <summary>How a calendar cell looks: <c>Outside</c> = not in the bookable window (placeholder).</summary>
public enum DeskDayKind
{
    Free,
    OwnElsewhere,

    /// <summary>A free day that is a public holiday or closure day of the site (T33): selectable after a confirmation.</summary>
    Holiday,
    Booked,
    Mine,
    Closed,
    Outside,
}
