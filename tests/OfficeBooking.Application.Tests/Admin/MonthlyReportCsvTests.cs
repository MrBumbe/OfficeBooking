using System.Text;
using OfficeBooking.Application.Admin.Attendance;
using OfficeBooking.Application.Admin.Dashboard;
using OfficeBooking.Application.Admin.Reports;

namespace OfficeBooking.Application.Tests.Admin;

/// <summary>Monthly report CSV files and helpers (T29, ADR-055): format, escaping, CSV injection, month rules, file names.</summary>
public class MonthlyReportCsvTests
{
    private static readonly DateOnly March = new(2027, 3, 1);

    [Theory]
    [InlineData("Jane Doe", "Jane Doe")]
    [InlineData("Doe; Jane", "\"Doe; Jane\"")]
    [InlineData("Jane \"JD\" Doe", "\"Jane \"\"JD\"\" Doe\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData("=HYPERLINK(\"http://x\")", "\"'=HYPERLINK(\"\"http://x\"\")\"")]
    [InlineData("+46 123", "'+46 123")]
    [InlineData("-1+1", "'-1+1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("DOMAIN\\jdoe", "DOMAIN\\jdoe")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Escape_QuotesWhenNeeded_AndNeutralisesFormulas(string? value, string expected) =>
        Assert.Equal(expected, MonthlyReportCsv.Escape(value));

    [Fact]
    public void Attendance_HasBomHeaderAndOneRowPerPerson()
    {
        var alice = Guid.CreateVersion7();
        var bob = Guid.CreateVersion7();
        var report = Report(attendance: Attendance(
            new AttendancePerson(alice, "Alice Doe", true, ["Project", "Sales"], [2], 2, 9, AttendanceLevel.Few),
            new AttendancePerson(bob, "=Bob", false, [], [0], 0, 0, AttendanceLevel.None)),
            usernames: new() { [alice] = "DOMAIN\\adoe", [bob] = "DOMAIN\\bob" });

        var bytes = MonthlyReportCsv.Attendance(report);

        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n");
        Assert.Equal(
            [
                "Site;Month;Name;Username;Active;Teams;Booked days;Open days;Percent;Level",
                "Site Alpha;2027-03;Alice Doe;DOMAIN\\adoe;Yes;Project, Sales;2;23;9;Few",
                "Site Alpha;2027-03;'=Bob;DOMAIN\\bob;No;;0;23;0;None",
                "",
            ],
            lines);
    }

    [Fact]
    public void Overview_HasOneRowPerDay()
    {
        var report = Report(overview: Overview(
            new DashboardDay(new DateOnly(2027, 3, 1), 3, 2, 4, true),
            new DashboardDay(new DateOnly(2027, 3, 6), 0, 0, 4, false)));

        var text = Encoding.UTF8.GetString(MonthlyReportCsv.Overview(report)[3..]);

        Assert.Equal(
            "Site;Date;Weekday;Open;Bookings;Occupied desks;Desks;Percent\r\n" +
            "Site Alpha;2027-03-01;Monday;Yes;3;2;4;50\r\n" +
            "Site Alpha;2027-03-06;Saturday;No;0;0;4;0\r\n",
            text);
    }

    [Fact]
    public void Csv_ForAMissingPart_Throws()
    {
        var report = Report();
        Assert.Throws<InvalidOperationException>(() => MonthlyReportCsv.Attendance(report));
        Assert.Throws<InvalidOperationException>(() => MonthlyReportCsv.Overview(report));
    }

    [Fact]
    public void ContainsPersonalData_OnlyWithNamedPeople()
    {
        Assert.False(Report().ContainsPersonalData);
        Assert.False(Report(overview: Overview()).ContainsPersonalData);
        Assert.True(Report(attendance: Attendance(new AttendancePerson(Guid.CreateVersion7(), "A", true, [], [0], 0, 0, AttendanceLevel.None))).ContainsPersonalData);
    }

    [Theory]
    [InlineData("Site Alpha", "site-alpha")]
    [InlineData("Älvsjö kontor", "alvsjo-kontor")]
    [InlineData("  HQ / Floor 3 ", "hq-floor-3")]
    [InlineData("../../etc", "etc")]
    [InlineData("???", "site")]
    public void Slug_IsFileNameSafe(string name, string expected) => Assert.Equal(expected, MonthlyReportService.Slug(name));

    [Theory]
    [InlineData(2026, 12, true)]
    [InlineData(2021, 12, true)]   // within five years back
    [InlineData(2021, 11, false)]
    [InlineData(2031, 12, true)]
    [InlineData(2032, 1, false)]
    [InlineData(2026, 13, false)]
    [InlineData(2026, 0, false)]
    [InlineData(1, 1, false)]
    public void IsValidMonth_AllowsFiveYearsEachWay(int year, int month, bool valid) =>
        Assert.Equal(valid, MonthlyReportService.IsValidMonth(year, month, new DateOnly(2026, 12, 1)));

    [Fact]
    public void DefaultMonth_IsTheLastCompleteMonth()
    {
        Assert.Equal(new DateOnly(2026, 11, 1), MonthlyReportService.DefaultMonth(new DateOnly(2026, 12, 1)));
        Assert.Equal(new DateOnly(2026, 12, 1), MonthlyReportService.DefaultMonth(new DateOnly(2027, 1, 31)));
    }

    [Theory]
    [InlineData("2026-10-01", "2026-12-31", "2026-11-01")] // attendance default (3 months): the last complete month
    [InlineData("2026-11-02", "2026-12-01", "2026-11-01")] // dashboard default (last 30 days)
    [InlineData("2026-12-01", "2026-12-14", "2026-12-01")] // only the current month: that month
    [InlineData("2026-03-01", "2026-05-31", "2026-05-01")] // an old period: its last month
    public void MonthFor_PicksTheLastCompleteMonthOfThePeriod(string from, string to, string expected) =>
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            MonthlyReportService.MonthFor(DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture),
                DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture), new DateOnly(2026, 12, 1)));

    private static MonthlyReport Report(DashboardReport? overview = null, AttendanceReport? attendance = null, Dictionary<Guid, string>? usernames = null) =>
        new(Guid.CreateVersion7(), "Site Alpha", March, March, new DateOnly(2027, 3, 31), new DateOnly(2027, 4, 2),
            new DateTimeOffset(2027, 4, 2, 10, 0, 0, TimeSpan.FromHours(2)), "DOMAIN\\jdoe", overview, attendance, usernames ?? []);

    private static AttendanceReport Attendance(params AttendancePerson[] people)
    {
        var total = new AttendanceGroup(null, null, null, people.Length, people.Sum(p => p.Days), 0, 0, [0], 0, 0);
        return new AttendanceReport(Guid.CreateVersion7(), "Site Alpha", true, null, null, March, new DateOnly(2027, 3, 31),
            new DateOnly(2027, 4, 2), 23, 0, [new AttendanceMonth(2027, 3, March, new DateOnly(2027, 3, 31), 23)], [], people, total, []);
    }

    private static DashboardReport Overview(params DashboardDay[] days) =>
        new(Guid.CreateVersion7(), "Site Alpha", 1, March, new DateOnly(2027, 3, 31), new DateOnly(2027, 4, 2),
            days.Sum(d => d.Bookings), 0, 0, 0, 0, null, days, [], [], []);
}
