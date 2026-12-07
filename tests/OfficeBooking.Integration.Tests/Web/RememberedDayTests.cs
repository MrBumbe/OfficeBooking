using OfficeBooking.Domain.Policies;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Cookie value of the remembered day (T38) and the "not today" label – no database.</summary>
public class RememberedDayTests
{
    private static readonly DateOnly Today = new(2026, 12, 7);

    [Fact]
    public void FormatAndParse_RoundTripAFullDay()
    {
        var day = new RememberedDay(Today.AddDays(2), BookingSlot.FullDay, null, null, Today);

        Assert.Equal("2026-12-09|FullDay|||2026-12-07", day.Format());
        Assert.Equal(day, RememberedDay.Parse(day.Format()));
    }

    [Fact]
    public void FormatAndParse_RoundTripCustomTimes()
    {
        var day = new RememberedDay(Today, BookingSlot.Custom, new TimeOnly(9, 30), new TimeOnly(14, 0), Today);

        Assert.Equal("2026-12-07|Custom|09:30|14:00|2026-12-07", day.Format());
        Assert.Equal(day, RememberedDay.Parse(day.Format()));
    }

    [Fact]
    public void Format_LeavesOutTimesOfAFixedSlot_AndAMissingSlot()
    {
        Assert.Equal("2026-12-09|Morning|||2026-12-07",
            new RememberedDay(Today.AddDays(2), BookingSlot.Morning, new TimeOnly(8, 0), new TimeOnly(12, 0), Today).Format());
        Assert.Equal("2026-12-09||||2026-12-07", new RememberedDay(Today.AddDays(2), null, null, null, Today).Format());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("2026-12-09|FullDay|||")]
    [InlineData("2026-12-09|FullDay||2026-12-07")]
    [InlineData("2026-13-09|FullDay|||2026-12-07")]
    [InlineData("2026-12-09|FullDay|||2026-12-07|extra")]
    [InlineData("09/12/2026|FullDay|||2026-12-07")]
    public void Parse_IgnoresMalformedValues(string? value)
    {
        Assert.Null(RememberedDay.Parse(value));
    }

    [Theory]
    [InlineData("2026-12-09|Bogus|||2026-12-07")]
    [InlineData("2026-12-09|3|||2026-12-07")] // numbers are not slot names
    [InlineData("2026-12-09|Custom|||2026-12-07")] // custom without times
    [InlineData("2026-12-09|Custom|25:00|14:00|2026-12-07")]
    public void Parse_DropsAnInvalidSlot_AndKeepsTheDay(string value)
    {
        var day = RememberedDay.Parse(value);

        Assert.NotNull(day);
        Assert.Equal(Today.AddDays(2), day.Date);
        Assert.Null(day.Slot);
        Assert.Null(day.Start);
        Assert.Null(day.End);
    }

    [Fact]
    public void KeepingSlot_TakesTheSlotOfTheCurrentDay()
    {
        var current = new RememberedDay(Today, BookingSlot.Custom, new TimeOnly(9, 0), new TimeOnly(11, 0), Today);

        Assert.Equal(new RememberedDay(Today.AddDays(-3), BookingSlot.Custom, new TimeOnly(9, 0), new TimeOnly(11, 0), Today),
            RememberedDay.KeepingSlot(Today.AddDays(-3), Today, current));
        Assert.Equal(new RememberedDay(Today.AddDays(1), null, null, null, Today), RememberedDay.KeepingSlot(Today.AddDays(1), Today, null));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "Tomorrow")]
    [InlineData(2, "In 2 days")]
    [InlineData(30, "In 30 days")]
    [InlineData(-1, "Yesterday")]
    [InlineData(-5, "5 days ago")]
    public void RelativeDay_LabelsEveryDayButToday(int days, string? expected)
    {
        Assert.Equal(expected, BookingDisplay.RelativeDay(Today.AddDays(days), Today));
    }
}
