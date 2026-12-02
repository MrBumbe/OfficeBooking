using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Layout of the multi-day picker calendar (T32) – pure logic, no database.</summary>
public class DeskDayCalendarTests
{
    private static readonly DateOnly Wed2Dec = new(2026, 12, 2);

    [Fact]
    public void Weekdays_AreFixedColumns_WithPlaceholdersOutsideTheWindow()
    {
        // Wed 2 Dec … Tue 8 Dec, weekends not allowed (left out of the window).
        var calendar = DeskDayCalendar.Build(Days(Wed2Dec, Weekdays(Wed2Dec, 5)));

        Assert.Equal(["Mo", "Tu", "We", "Th", "Fr"], calendar.Weekdays);
        Assert.Equal([49, 50], calendar.Weeks.Select(w => w.Number));
        Assert.All(calendar.Weeks, w => Assert.Equal(5, w.Cells.Count));

        var first = calendar.Weeks[0].Cells;
        Assert.Equal(["2026-11-30", "2026-12-01", "2026-12-02"], first.Take(3).Select(c => c.Date));
        Assert.False(first[0].IsDay); // Mon 30 Nov – before today
        Assert.Equal("1 Dec", first[1].Text); // month change shows the month
        Assert.True(first[2].IsDay);
        Assert.True(first[2].Selected); // the day of the dialog is picked from the start
        Assert.Equal("2", first[2].Text);

        var second = calendar.Weeks[1].Cells;
        Assert.True(second[1].IsDay); // Tue 8 Dec – last day
        Assert.False(second[2].IsDay); // Wed 9 Dec – after the window
        Assert.Equal("December 2026", calendar.Title);
    }

    [Fact]
    public void WeekendColumns_AreShownOnlyWhenTheWindowHasWeekendDays()
    {
        var days = Enumerable.Range(0, 7).Select(i => new DeskDay(Wed2Dec.AddDays(i), DeskDayStatus.Free)).ToList();

        var calendar = DeskDayCalendar.Build(Days(Wed2Dec, days));

        Assert.Equal(7, calendar.Weekdays.Count);
        Assert.Equal("Su", calendar.Weekdays[^1]);
        Assert.Equal("2026-12-06", calendar.Weeks[0].Cells[6].Date);
        Assert.True(calendar.Weeks[0].Cells[6].IsDay);
    }

    [Fact]
    public void EveryStatus_HasItsOwnIconAndStyle_AndAFullAccessibleLabel()
    {
        var days = new List<DeskDay>
        {
            new(Wed2Dec, DeskDayStatus.Free),
            new(Wed2Dec.AddDays(1), DeskDayStatus.Booked),
            new(Wed2Dec.AddDays(2), DeskDayStatus.Mine),
            new(Wed2Dec.AddDays(5), DeskDayStatus.Closed, "Office closed"),
            new(Wed2Dec.AddDays(6), DeskDayStatus.Free, OwnDeskCode: "A-12"),
        };

        var cells = DeskDayCalendar.Build(Days(Wed2Dec, days)).Weeks.SelectMany(w => w.Cells).Where(c => c.IsDay).ToList();

        Assert.Equal(
            [DeskDayKind.Free, DeskDayKind.Booked, DeskDayKind.Mine, DeskDayKind.Closed, DeskDayKind.OwnElsewhere],
            cells.Select(c => c.Kind));
        Assert.Null(cells[0].Icon);
        var icons = cells.Skip(1).Select(c => c.Icon).ToList();
        Assert.Equal(icons.Count, icons.Distinct().Count()); // shapes differ, not only colours
        Assert.All(icons, Assert.NotNull);
        Assert.Equal(["free", "booked", "mine", "closed", "own"], cells.Select(c => c.Css));
        Assert.Equal("Thu 3 Dec – Booked", cells[1].Label);
        Assert.Equal("Mon 7 Dec – Office closed", cells[3].Label);
        Assert.Equal("You have desk A-12 then", cells[4].Note);
        Assert.True(cells[4].IsFree);
        Assert.True(cells[4].Own);
        Assert.False(cells[1].IsFree);
    }

    [Fact]
    public void Legend_ListsOnlyTheStatusesShown_PlusSelected_AndTitleSpansMonths()
    {
        var days = Weekdays(new DateOnly(2026, 12, 30), 3).ToList(); // 30 Dec, 31 Dec, 1 Jan
        days[1] = days[1] with { Status = DeskDayStatus.Booked };

        var calendar = DeskDayCalendar.Build(Days(new DateOnly(2026, 12, 30), days));

        Assert.Equal(["booked", "selected"], calendar.Legend.Select(l => l.Css));
        Assert.Equal("December 2026 – January 2027", calendar.Title);
        Assert.Equal("1 Jan", calendar.Weeks[0].Cells[4].Text);
    }

    [Fact]
    public void Holidays_HaveTheirOwnLook_StaySelectable_AndAreNamedOnOtherStatuses()
    {
        var days = new List<DeskDay>
        {
            new(new DateOnly(2026, 12, 23), DeskDayStatus.Free),
            new(new DateOnly(2026, 12, 24), DeskDayStatus.Free, Holiday: "Christmas Eve"),
            new(new DateOnly(2026, 12, 25), DeskDayStatus.Booked, Holiday: "Christmas Day"),
            new(new DateOnly(2026, 12, 28), DeskDayStatus.Closed, "Too far ahead", Holiday: "Bridge day"),
        };

        var calendar = DeskDayCalendar.Build(Days(new DateOnly(2026, 12, 23), days));
        var cells = calendar.Weeks.SelectMany(w => w.Cells).Where(c => c.IsDay).ToList();

        Assert.Equal([DeskDayKind.Free, DeskDayKind.Holiday, DeskDayKind.Booked, DeskDayKind.Closed], cells.Select(c => c.Kind));
        Assert.True(cells[1].IsFree);
        Assert.False(cells[1].Selected); // only the dialog's own day is picked from the start
        Assert.Equal(("bi-flag-fill", "holiday", "Christmas Eve"), (cells[1].Icon, cells[1].Css, cells[1].Holiday));
        Assert.Equal("Thu 24 Dec – Christmas Eve (holiday)", cells[1].Label);
        Assert.Equal("Christmas Day (holiday) – Booked", cells[2].Note);
        Assert.Equal("Bridge day (holiday) – Too far ahead", cells[3].Note);
        Assert.Equal("holiday", calendar.Legend[0].Css);
        Assert.NotEqual(DeskDayCalendar.Icon(DeskDayKind.Closed), DeskDayCalendar.Icon(DeskDayKind.Holiday));
    }

    [Fact]
    public void NoDays_GiveAnEmptyCalendar()
    {
        var calendar = DeskDayCalendar.Build(Days(Wed2Dec, []));

        Assert.Empty(calendar.Weeks);
        Assert.Empty(calendar.Legend);
    }

    private static DeskDays Days(DateOnly requested, IReadOnlyList<DeskDay> days) =>
        new(Guid.NewGuid(), "D01", BookingRequest.FullDay(requested), days);

    private static List<DeskDay> Weekdays(DateOnly from, int count)
    {
        var days = new List<DeskDay>();
        for (var date = from; days.Count < count; date = date.AddDays(1))
        {
            if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                days.Add(new DeskDay(date, DeskDayStatus.Free));
            }
        }

        return days;
    }
}
