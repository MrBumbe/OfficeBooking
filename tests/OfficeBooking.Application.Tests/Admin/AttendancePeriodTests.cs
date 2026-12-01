using OfficeBooking.Application.Admin.Attendance;

namespace OfficeBooking.Application.Tests.Admin;

/// <summary>How attendance (T28) resolves its period and classifies few / no booked days.</summary>
public class AttendancePeriodTests
{
    private static readonly DateOnly Today = new(2027, 3, 10);

    [Fact]
    public void NoDates_AreTheLastThreeWholeMonths_EndingWithThisMonth() =>
        Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 3, 31)), AttendanceQueries.ResolvePeriod(null, null, Today));

    [Fact]
    public void OnlyFrom_RunsToTheEndOfItsMonth() =>
        Assert.Equal((new DateOnly(2026, 11, 15), new DateOnly(2026, 11, 30)),
            AttendanceQueries.ResolvePeriod(new DateOnly(2026, 11, 15), null, Today));

    [Fact]
    public void OnlyTo_StartsAtTheBeginningOfItsMonth() =>
        Assert.Equal((new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 20)),
            AttendanceQueries.ResolvePeriod(null, new DateOnly(2027, 2, 20), Today));

    [Fact]
    public void ReversedDates_AreSwapped() =>
        Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31)),
            AttendanceQueries.ResolvePeriod(new DateOnly(2027, 1, 31), new DateOnly(2027, 1, 1), Today));

    [Fact]
    public void LongPeriods_AreCutToTheMaximum()
    {
        var (from, to) = AttendanceQueries.ResolvePeriod(new DateOnly(2025, 1, 1), new DateOnly(2027, 1, 1), Today);

        Assert.Equal(new DateOnly(2025, 1, 1), from);
        Assert.Equal(AttendanceQueries.MaxDays, to.DayNumber - from.DayNumber + 1);
    }

    [Fact]
    public void AbsurdDates_FallBackToTheDefault() =>
        Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 3, 31)),
            AttendanceQueries.ResolvePeriod(new DateOnly(1900, 1, 1), new DateOnly(1900, 1, 2), Today));

    [Theory]
    [InlineData(0, 20, AttendanceLevel.None)]
    [InlineData(1, 20, AttendanceLevel.Few)]
    [InlineData(3, 20, AttendanceLevel.Few)]   // 15 %
    [InlineData(4, 20, AttendanceLevel.Normal)] // exactly 20 %
    [InlineData(20, 20, AttendanceLevel.Normal)]
    [InlineData(0, 0, AttendanceLevel.Normal)]  // no open days: nobody is flagged
    public void Level_FlagsNoneAndFewerThanTheThreshold(int days, int openDays, AttendanceLevel expected) =>
        Assert.Equal(expected, AttendanceQueries.LevelOf(days, openDays));
}
