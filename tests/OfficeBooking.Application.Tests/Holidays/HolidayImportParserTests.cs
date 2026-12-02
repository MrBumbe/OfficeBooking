using OfficeBooking.Application.Holidays;

namespace OfficeBooking.Application.Tests.Holidays;

public class HolidayImportParserTests
{
    [Fact]
    public void Csv_ReadsDatesAndNames_WithHeaderQuotesAndSeparators()
    {
        var result = HolidayImportParser.Parse(
            "﻿date,name\r\n" +
            "2027-01-01,New Year's Day\r\n" +
            "2027-05-01;Labour Day\n" +
            "2027-12-25\t\"Christmas Day, first\"\n" +
            "# a comment\n" +
            "\n");

        Assert.Empty(result.Problems);
        Assert.Equal(
            [(new DateOnly(2027, 1, 1), "New Year's Day"), (new DateOnly(2027, 5, 1), "Labour Day"), (new DateOnly(2027, 12, 25), "Christmas Day, first")],
            result.Days.Select(d => (d.Date, d.Name)));
    }

    [Fact]
    public void Csv_ReportsBadLines_AndKeepsTheRest()
    {
        var result = HolidayImportParser.ParseCsv("2027-01-01,New Year\n01.05.2027,Labour Day\n2027-06-06,\n1999-01-01,Too early\n");

        Assert.Single(result.Days);
        Assert.Equal(3, result.Problems.Count);
        Assert.Contains("Line 2", result.Problems[0], StringComparison.Ordinal);
        Assert.Contains("no name", result.Problems[1], StringComparison.Ordinal);
        Assert.Contains("outside", result.Problems[2], StringComparison.Ordinal);
    }

    [Fact]
    public void ICalendar_ReadsAllDayEvents_UnfoldsLines_AndExpandsMultiDayEvents()
    {
        const string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VEVENT
            DTSTART;VALUE=DATE:20270101
            DTEND;VALUE=DATE:20270102
            SUMMARY:New Year's Day
            END:VEVENT
            BEGIN:VEVENT
            DTSTART;VALUE=DATE:20271224
            DTEND;VALUE=DATE:20271227
            SUMMARY:Christmas\, holidays
            END:VEVENT
            BEGIN:VEVENT
            DTSTART:20270501T000000Z
            SUMMARY:Labour
              Day
            END:VEVENT
            END:VCALENDAR
            """;

        var result = HolidayImportParser.Parse(ics);

        Assert.Empty(result.Problems);
        Assert.Equal(
            [
                (new DateOnly(2027, 1, 1), "New Year's Day"),
                (new DateOnly(2027, 12, 24), "Christmas, holidays"),
                (new DateOnly(2027, 12, 25), "Christmas, holidays"),
                (new DateOnly(2027, 12, 26), "Christmas, holidays"),
                (new DateOnly(2027, 5, 1), "Labour Day"),
            ],
            result.Days.Select(d => (d.Date, d.Name)));
    }

    [Fact]
    public void ICalendar_SkipsRepeatingEventsAndEventsWithoutDate()
    {
        const string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            DTSTART;VALUE=DATE:20270101
            RRULE:FREQ=YEARLY
            SUMMARY:New Year's Day
            END:VEVENT
            BEGIN:VEVENT
            SUMMARY:No date
            END:VEVENT
            END:VCALENDAR
            """;

        var result = HolidayImportParser.Parse(ics);

        Assert.Empty(result.Days);
        Assert.Equal(2, result.Problems.Count);
        Assert.Contains("repeating", result.Problems[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Problems_AreCapped()
    {
        var lines = string.Join("\n", Enumerable.Range(0, 50).Select(i => $"x{i},bad"));
        var result = HolidayImportParser.ParseCsv("2027-01-01,First\n" + lines);

        Assert.Equal(21, result.Problems.Count);
        Assert.Contains("More problems", result.Problems[^1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2026, 9, 30, new[] { 2026 })]
    [InlineData(2026, 10, 1, new[] { 2026, 2027 })]
    [InlineData(2027, 1, 1, new[] { 2027 })]
    public void Coverage_ExpectsNextYearFromOctober(int year, int month, int day, int[] expected) =>
        Assert.Equal(expected, HolidayCoverage.YearsToCheck(new DateOnly(year, month, day)));
}
