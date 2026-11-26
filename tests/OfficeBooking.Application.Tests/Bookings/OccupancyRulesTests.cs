using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Application.Tests.Bookings;

/// <summary>Occupancy arithmetic, the site-local day and the "who booked" privacy rule (T17).</summary>
public class OccupancyRulesTests
{
    private static readonly Guid Alpha = Guid.CreateVersion7();
    private static readonly Guid Beta = Guid.CreateVersion7();
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 10, 0)]
    [InlineData(1, 3, 33)]
    [InlineData(2, 3, 67)]
    [InlineData(1, 8, 13)] // 12.5 rounds away from zero
    [InlineData(10, 10, 100)]
    [InlineData(12, 10, 100)] // never above 100
    public void Percent_RoundsAndCaps(int occupied, int capacity, int expected) =>
        Assert.Equal(expected, Occupancy.Percent(occupied, capacity));

    [Fact]
    public void DayUtc_IsTheSiteLocalCalendarDay()
    {
        var (start, end) = Occupancy.DayUtc(new DateOnly(2027, 3, 2), Stockholm);

        Assert.Equal(new DateTimeOffset(2027, 3, 1, 23, 0, 0, TimeSpan.Zero), start);
        Assert.Equal(new DateTimeOffset(2027, 3, 2, 23, 0, 0, TimeSpan.Zero), end);
    }

    [Fact]
    public void DayUtc_OnDstChangeDays_Has23And25Hours()
    {
        var (springStart, springEnd) = Occupancy.DayUtc(new DateOnly(2027, 3, 28), Stockholm);
        var (autumnStart, autumnEnd) = Occupancy.DayUtc(new DateOnly(2027, 10, 31), Stockholm);

        Assert.Equal(TimeSpan.FromHours(23), springEnd - springStart);
        Assert.Equal(TimeSpan.FromHours(25), autumnEnd - autumnStart);
    }

    [Fact]
    public void DayUtc_WhenMidnightDoesNotExist_StartsAtTheFirstValidTime()
    {
        // A zone (UTC-4) that jumps from 00:00 to 01:00 on the first Sunday of September.
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 9, 1, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 4, 1, DayOfWeek.Sunday));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test/MidnightDst", TimeSpan.FromHours(-4), "Test", "Test", "Test DST", [rule]);

        var (start, end) = Occupancy.DayUtc(new DateOnly(2027, 9, 5), zone); // Sunday 5 Sep 2027

        Assert.Equal(new DateTimeOffset(2027, 9, 5, 4, 0, 0, TimeSpan.Zero), start); // 01:00 local (UTC-3)
        Assert.Equal(new DateTimeOffset(2027, 9, 6, 3, 0, 0, TimeSpan.Zero), end);
    }

    [Theory]
    [InlineData(null, "2027-03-01")]
    [InlineData("2027-03-05", "2027-03-05")]
    [InlineData("2022-03-01", "2022-03-01")] // exactly 5 years back is still allowed
    [InlineData("2022-02-28", "2027-03-01")]
    [InlineData("2032-03-02", "2027-03-01")]
    public void Resolve_FallsBackToTodayForMissingOrFarDates(string? date, string expected) =>
        Assert.Equal(
            DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            OccupancyQueries.Resolve(date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), new DateOnly(2027, 3, 1)));

    [Fact]
    public void BookedBy_WhenTheSiteShowsNames_IsVisibleToEveryone() =>
        Assert.True(BookedByVisibility.CanSeeNames(new Scope(false, [], []), Alpha, siteShowsBookedBy: true));

    [Fact]
    public void BookedBy_WhenTheSiteHidesNames_IsHiddenFromRegularUsersAndOtherSitesStaff()
    {
        Assert.False(BookedByVisibility.CanSeeNames(new Scope(false, [], []), Alpha, siteShowsBookedBy: false));
        Assert.False(BookedByVisibility.CanSeeNames(new Scope(false, [Beta], []), Alpha, siteShowsBookedBy: false));
        Assert.False(BookedByVisibility.CanSeeNames(new Scope(false, [], [Beta]), Alpha, siteShowsBookedBy: false));
    }

    [Fact]
    public void BookedBy_WhenTheSiteHidesNames_IsVisibleToTheSitesAdminsManagersAndGlobalAdmins()
    {
        Assert.True(BookedByVisibility.CanSeeNames(new Scope(true, [], []), Alpha, siteShowsBookedBy: false));
        Assert.True(BookedByVisibility.CanSeeNames(new Scope(false, [Alpha], []), Alpha, siteShowsBookedBy: false));
        Assert.True(BookedByVisibility.CanSeeNames(new Scope(false, [], [Alpha]), Alpha, siteShowsBookedBy: false));
    }

    private sealed class Scope(bool isGlobalAdmin, Guid[] siteIds, Guid[] managedSiteIds) : IAccessScope
    {
        public bool IsGlobalAdmin { get; } = isGlobalAdmin;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = siteIds.ToHashSet();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = managedSiteIds.ToHashSet();
    }
}
