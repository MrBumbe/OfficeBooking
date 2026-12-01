using OfficeBooking.Application.Admin.Dashboard;

namespace OfficeBooking.Application.Tests.Admin;

/// <summary>How the dashboard (T21) resolves its period from the From/To query values.</summary>
public class DashboardPeriodTests
{
    private static readonly DateOnly Today = new(2027, 3, 10);

    [Fact]
    public void NoDates_AreTheLast30DaysUpToToday() =>
        Assert.Equal((new DateOnly(2027, 2, 9), Today), DashboardQueries.ResolvePeriod(null, null, Today));

    [Fact]
    public void OnlyFrom_Covers30DaysFromIt() =>
        Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 30)), DashboardQueries.ResolvePeriod(new DateOnly(2027, 1, 1), null, Today));

    [Fact]
    public void OnlyTo_Covers30DaysUpToIt() =>
        Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 30)), DashboardQueries.ResolvePeriod(null, new DateOnly(2027, 1, 30), Today));

    [Fact]
    public void ReversedDates_AreSwapped() =>
        Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31)),
            DashboardQueries.ResolvePeriod(new DateOnly(2027, 1, 31), new DateOnly(2027, 1, 1), Today));

    [Fact]
    public void LongPeriods_AreCutTo366Days()
    {
        var (from, to) = DashboardQueries.ResolvePeriod(new DateOnly(2025, 1, 1), new DateOnly(2027, 1, 1), Today);

        Assert.Equal(new DateOnly(2025, 1, 1), from);
        Assert.Equal(DashboardQueries.MaxDays, to.DayNumber - from.DayNumber + 1);
    }

    [Fact]
    public void AbsurdDates_FallBackToTheDefault() =>
        Assert.Equal((new DateOnly(2027, 2, 9), Today), DashboardQueries.ResolvePeriod(new DateOnly(1900, 1, 1), new DateOnly(1900, 1, 2), Today));
}
