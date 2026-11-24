using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Domain.Tests.Policies;

public class BookingPolicyTests
{
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    // Wednesday 2026-06-10 08:00 Stockholm (CEST, UTC+2).
    private static readonly DateTimeOffset Now = new(2026, 6, 10, 6, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 6, 10);
    private static readonly DateOnly Thursday = new(2026, 6, 11);
    private static readonly DateOnly Saturday = new(2026, 6, 13);

    private static BookingPolicy Policy(Func<BookingPolicySettings, BookingPolicySettings>? configure = null) =>
        BookingPolicy.CreateGlobalDefault((configure ?? (s => s))(BookingPolicySettings.Default));

    [Fact]
    public void FullDay_ResolvesWorkdayInSiteTimeZone()
    {
        var result = Policy().Evaluate(BookingRequest.FullDay(Thursday), Stockholm, Now, 0);

        Assert.True(result.IsAllowed);
        Assert.Equal(new DateTimeOffset(2026, 6, 11, 6, 0, 0, TimeSpan.Zero), result.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 6, 11, 15, 0, 0, TimeSpan.Zero), result.EndUtc);
    }

    [Fact]
    public void HalfDays_SplitAtConfiguredTime()
    {
        var policy = Policy();

        var morning = policy.Evaluate(BookingRequest.Morning(Thursday), Stockholm, Now, 0);
        var afternoon = policy.Evaluate(BookingRequest.Afternoon(Thursday), Stockholm, Now, 0);

        Assert.Equal(new DateTimeOffset(2026, 6, 11, 10, 0, 0, TimeSpan.Zero), morning.EndUtc);
        Assert.Equal(morning.EndUtc, afternoon.StartUtc);
        Assert.True(morning.IsAllowed);
        Assert.True(afternoon.IsAllowed);
    }

    [Fact]
    public void ModeNotAllowed_IsReported()
    {
        var result = Policy().Evaluate(BookingRequest.Custom(Thursday, new(9, 0), new(10, 0)), Stockholm, Now, 0);

        Assert.False(result.IsAllowed);
        Assert.True(result.Has(PolicyViolationCode.ModeNotAllowed));
    }

    [Fact]
    public void HalfDayNotAllowed_WhenOnlyFullDay()
    {
        var policy = Policy(s => s with { AllowedModes = BookingModes.FullDay });

        Assert.True(policy.Evaluate(BookingRequest.Morning(Thursday), Stockholm, Now, 0).Has(PolicyViolationCode.ModeNotAllowed));
        Assert.True(policy.Evaluate(BookingRequest.FullDay(Thursday), Stockholm, Now, 0).IsAllowed);
    }

    [Fact]
    public void DateInPast_IsReported()
    {
        var result = Policy().Evaluate(BookingRequest.FullDay(Today.AddDays(-1)), Stockholm, Now, 0);

        Assert.True(result.Has(PolicyViolationCode.DateInPast));
        Assert.False(result.Has(PolicyViolationCode.AlreadyEnded));
    }

    [Fact]
    public void Today_BeforeWorkdayEnd_IsAllowed()
    {
        var result = Policy().Evaluate(BookingRequest.FullDay(Today), Stockholm, Now.AddHours(3), 0);

        Assert.True(result.IsAllowed);
    }

    [Fact]
    public void Today_AfterWorkdayEnd_IsAlreadyEnded()
    {
        var evening = new DateTimeOffset(2026, 6, 10, 16, 0, 0, TimeSpan.Zero); // 18:00 local

        var result = Policy().Evaluate(BookingRequest.FullDay(Today), Stockholm, evening, 0);

        Assert.True(result.Has(PolicyViolationCode.AlreadyEnded));
    }

    [Fact]
    public void Today_IsDeterminedInSiteTimeZone()
    {
        // 23:30 UTC on 10 June is already 01:30 on 11 June in Stockholm → 10 June is in the past there.
        var lateUtc = new DateTimeOffset(2026, 6, 10, 23, 30, 0, TimeSpan.Zero);

        var result = Policy().Evaluate(BookingRequest.FullDay(Today), Stockholm, lateUtc, 0);

        Assert.True(result.Has(PolicyViolationCode.DateInPast));
    }

    [Fact]
    public void MaxDaysAhead_BoundaryIsInclusive()
    {
        var policy = Policy(s => s with { MaxDaysAhead = 14, AllowWeekends = true });

        Assert.True(policy.Evaluate(BookingRequest.FullDay(Today.AddDays(14)), Stockholm, Now, 0).IsAllowed);
        Assert.True(policy.Evaluate(BookingRequest.FullDay(Today.AddDays(15)), Stockholm, Now, 0).Has(PolicyViolationCode.TooFarAhead));
    }

    [Fact]
    public void Weekend_RejectedUnlessAllowed()
    {
        Assert.True(Policy().Evaluate(BookingRequest.FullDay(Saturday), Stockholm, Now, 0).Has(PolicyViolationCode.WeekendNotAllowed));
        Assert.True(Policy(s => s with { AllowWeekends = true }).Evaluate(BookingRequest.FullDay(Saturday), Stockholm, Now, 0).IsAllowed);
    }

    [Fact]
    public void MaxActiveBookings_RejectsWhenLimitReached()
    {
        var policy = Policy(s => s with { MaxActiveBookingsPerUser = 2 });

        Assert.True(policy.Evaluate(BookingRequest.FullDay(Thursday), Stockholm, Now, 1).IsAllowed);
        Assert.True(policy.Evaluate(BookingRequest.FullDay(Thursday), Stockholm, Now, 2).Has(PolicyViolationCode.TooManyActiveBookings));
        Assert.True(Policy(s => s with { MaxActiveBookingsPerUser = null }).Evaluate(BookingRequest.FullDay(Thursday), Stockholm, Now, 500).IsAllowed);
    }

    [Fact]
    public void Custom_WithinWorkingHours_IsAllowed()
    {
        var policy = Policy(s => s with { AllowedModes = BookingModes.All });

        var result = policy.Evaluate(BookingRequest.Custom(Thursday, new(9, 30), new(11, 15)), Stockholm, Now, 0);

        Assert.True(result.IsAllowed);
        Assert.Equal(new DateTimeOffset(2026, 6, 11, 7, 30, 0, TimeSpan.Zero), result.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 6, 11, 9, 15, 0, TimeSpan.Zero), result.EndUtc);
    }

    [Fact]
    public void Custom_OutsideWorkingHours_IsReported()
    {
        var policy = Policy(s => s with { AllowedModes = BookingModes.All });

        var result = policy.Evaluate(BookingRequest.Custom(Thursday, new(7, 0), new(9, 0)), Stockholm, Now, 0);

        Assert.True(result.Has(PolicyViolationCode.OutsideWorkingHours));
        Assert.False(result.IsAllowed);
    }

    [Fact]
    public void Custom_MissingOrReversedTimes_AreReported()
    {
        var policy = Policy(s => s with { AllowedModes = BookingModes.All });

        var missing = policy.Evaluate(new BookingRequest(BookingSlot.Custom, Thursday), Stockholm, Now, 0);
        var reversed = policy.Evaluate(BookingRequest.Custom(Thursday, new(11, 0), new(10, 0)), Stockholm, Now, 0);

        Assert.True(missing.Has(PolicyViolationCode.MissingCustomTimes));
        Assert.Null(missing.StartUtc);
        Assert.True(reversed.Has(PolicyViolationCode.InvalidTimeRange));
    }

    [Fact]
    public void MaxDuration_IsEnforced()
    {
        var policy = Policy(s => s with { AllowedModes = BookingModes.All, MaxDuration = TimeSpan.FromHours(4) });

        Assert.True(policy.Evaluate(BookingRequest.Custom(Thursday, new(9, 0), new(13, 0)), Stockholm, Now, 0).IsAllowed);
        var tooLong = policy.Evaluate(BookingRequest.Custom(Thursday, new(9, 0), new(13, 1)), Stockholm, Now, 0);
        Assert.True(tooLong.Has(PolicyViolationCode.DurationTooLong));
        Assert.Contains("4 h", tooLong.Violations.Single().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MultipleViolations_AreAllCollected()
    {
        var result = Policy().Evaluate(
            BookingRequest.Custom(new DateOnly(2026, 7, 10), new(9, 0), new(10, 0)), // Friday, 30 days ahead
            Stockholm, Now, 100);

        Assert.True(result.Has(PolicyViolationCode.ModeNotAllowed));
        Assert.True(result.Has(PolicyViolationCode.TooFarAhead));
        Assert.True(result.Has(PolicyViolationCode.TooManyActiveBookings));
    }

    // ---- Time zone / DST edge cases ----

    [Fact]
    public void FullDay_UtcOffsetFollowsDaylightSavingTime()
    {
        var policy = Policy(s => s with { MaxDaysAhead = 365 });
        var winterNow = new DateTimeOffset(2026, 1, 12, 6, 0, 0, TimeSpan.Zero);

        var winter = policy.Evaluate(BookingRequest.FullDay(new DateOnly(2026, 1, 13)), Stockholm, winterNow, 0);
        var summer = policy.Evaluate(BookingRequest.FullDay(new DateOnly(2026, 7, 14)), Stockholm, winterNow, 0);

        Assert.Equal(new DateTimeOffset(2026, 1, 13, 7, 0, 0, TimeSpan.Zero), winter.StartUtc); // CET  UTC+1
        Assert.Equal(new DateTimeOffset(2026, 7, 14, 6, 0, 0, TimeSpan.Zero), summer.StartUtc); // CEST UTC+2
    }

    [Fact]
    public void Custom_SpanningSpringForward_DurationIsElapsedTime()
    {
        // 2026-03-29: clocks go 02:00 → 03:00 in Stockholm. 01:00–05:00 local is only 3 hours elapsed.
        var policy = Policy(s => s with
        {
            AllowedModes = BookingModes.All,
            WorkdayStart = new TimeOnly(0, 0),
            WorkdayEnd = new TimeOnly(23, 59),
            AllowWeekends = true,
            MaxDuration = TimeSpan.FromHours(3),
        });
        var now = new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.Zero);

        var result = policy.Evaluate(BookingRequest.Custom(new DateOnly(2026, 3, 29), new(1, 0), new(5, 0)), Stockholm, now, 0);

        Assert.True(result.IsAllowed);
        Assert.Equal(TimeSpan.FromHours(3), result.EndUtc - result.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 0, 0, 0, TimeSpan.Zero), result.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 3, 0, 0, TimeSpan.Zero), result.EndUtc);
    }

    [Fact]
    public void Custom_InsideSpringForwardGap_IsInvalidLocalTime()
    {
        var policy = Policy(s => s with
        {
            AllowedModes = BookingModes.All,
            WorkdayStart = new TimeOnly(0, 0),
            WorkdayEnd = new TimeOnly(23, 59),
            AllowWeekends = true,
        });
        var now = new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.Zero);

        var result = policy.Evaluate(BookingRequest.Custom(new DateOnly(2026, 3, 29), new(2, 30), new(5, 0)), Stockholm, now, 0);

        Assert.True(result.Has(PolicyViolationCode.InvalidLocalTime));
        Assert.False(result.IsAllowed);
        Assert.Null(result.StartUtc);
    }

    [Fact]
    public void Custom_SpanningFallBack_DurationIncludesRepeatedHour()
    {
        // 2026-10-25: clocks go 03:00 → 02:00 in Stockholm. 01:00–04:00 local is 4 hours elapsed;
        // ambiguous local times are interpreted as standard time.
        var policy = Policy(s => s with
        {
            AllowedModes = BookingModes.All,
            WorkdayStart = new TimeOnly(0, 0),
            WorkdayEnd = new TimeOnly(23, 59),
            AllowWeekends = true,
        });
        var now = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

        var result = policy.Evaluate(BookingRequest.Custom(new DateOnly(2026, 10, 25), new(1, 0), new(4, 0)), Stockholm, now, 0);

        Assert.True(result.IsAllowed);
        Assert.Equal(TimeSpan.FromHours(4), result.EndUtc - result.StartUtc);
    }

    [Fact]
    public void SameLocalSlot_DiffersInUtcBetweenSiteTimeZones()
    {
        var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var policy = Policy();

        var stockholm = policy.Evaluate(BookingRequest.FullDay(Thursday), Stockholm, Now, 0);
        var ny = policy.Evaluate(BookingRequest.FullDay(Thursday), newYork, Now, 0);

        Assert.Equal(TimeSpan.FromHours(6), ny.StartUtc - stockholm.StartUtc);
    }

    // ---- Cancellation ----

    [Fact]
    public void Cancellation_NoCutoff_AllowedUntilEnd()
    {
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid(), Now.AddHours(1), Now.AddHours(9), Now);

        Assert.Empty(Policy().EvaluateCancellation(booking, Now.AddHours(2)));
    }

    [Fact]
    public void Cancellation_WithinCutoff_IsRejected()
    {
        var policy = Policy(s => s with { CancellationCutoff = TimeSpan.FromHours(2) });
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid(), Now.AddHours(3), Now.AddHours(9), Now);

        Assert.Empty(policy.EvaluateCancellation(booking, Now.AddHours(1)));
        var violations = policy.EvaluateCancellation(booking, Now.AddHours(1).AddMinutes(1));
        Assert.Equal(PolicyViolationCode.CancellationCutoffPassed, Assert.Single(violations).Code);
    }

    // ---- Settings / factory ----

    [Fact]
    public void CreateForSite_SetsSiteAndSettings()
    {
        var siteId = Guid.NewGuid();
        var settings = BookingPolicySettings.Default with { MaxDaysAhead = 30 };

        var policy = BookingPolicy.CreateForSite(siteId, settings);

        Assert.Equal(siteId, policy.SiteId);
        Assert.False(policy.IsGlobalDefault);
        Assert.Equal(settings, policy.Settings);
        Assert.True(BookingPolicy.CreateGlobalDefault().IsGlobalDefault);
    }

    public static TheoryData<BookingPolicySettings> InvalidSettings() => new()
    {
        BookingPolicySettings.Default with { AllowedModes = BookingModes.None },
        BookingPolicySettings.Default with { AllowedModes = (BookingModes)64 },
        BookingPolicySettings.Default with { WorkdayStart = new(17, 0), WorkdayEnd = new(8, 0) },
        BookingPolicySettings.Default with { HalfDaySplit = new(8, 0) },
        BookingPolicySettings.Default with { HalfDaySplit = new(18, 0) },
        BookingPolicySettings.Default with { MaxDaysAhead = -1 },
        BookingPolicySettings.Default with { MaxDaysAhead = 366 },
        BookingPolicySettings.Default with { MaxDuration = TimeSpan.Zero },
        BookingPolicySettings.Default with { MaxActiveBookingsPerUser = 0 },
        BookingPolicySettings.Default with { CancellationCutoff = TimeSpan.FromHours(-1) },
        BookingPolicySettings.Default with { AutoReleaseMinutes = 0 },
    };

    [Theory]
    [MemberData(nameof(InvalidSettings))]
    public void Update_InvalidSettings_Throws(BookingPolicySettings settings)
    {
        var policy = BookingPolicy.CreateGlobalDefault();

        Assert.Throws<DomainValidationException>(() => policy.Update(settings));
        Assert.Equal(BookingPolicySettings.Default, policy.Settings);
    }
}
