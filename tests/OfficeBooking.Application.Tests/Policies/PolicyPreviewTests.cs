using OfficeBooking.Application.Policies;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Tests.Policies;

public class PolicyPreviewTests
{
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    // Wednesday 2026-11-25 13:00 in Stockholm (UTC+1).
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Choose_PrefersSiteOverride_ThenGlobal_ThenBuiltIn()
    {
        var global = BookingPolicy.CreateGlobalDefault();
        var site = BookingPolicy.CreateForSite(Guid.NewGuid(), BookingPolicySettings.Default with { MaxDaysAhead = 3 });

        Assert.Equal(PolicySource.SiteOverride, EffectivePolicy.Choose(site, global).Source);
        Assert.Same(site, EffectivePolicy.Choose(site, global).Policy);
        Assert.Equal(PolicySource.GlobalDefault, EffectivePolicy.Choose(null, global).Source);
        Assert.Same(global, EffectivePolicy.Choose(null, global).Policy);

        var builtIn = EffectivePolicy.Choose(null, null);
        Assert.Equal(PolicySource.BuiltInDefault, builtIn.Source);
        Assert.Equal(BookingPolicySettings.Default, builtIn.Policy.Settings);
    }

    [Fact]
    public void Build_ShowsWindowAndSlotsOfNextWorkday_InLocalTimeAndUtc()
    {
        var policy = BookingPolicy.CreateGlobalDefault(); // full + half day, 08–17, split 12, 14 days, no weekends

        var preview = PolicyPreview.Build(policy, Stockholm, Now);

        Assert.Equal(new DateOnly(2026, 11, 25), preview.TodayLocal);
        Assert.Equal(new DateOnly(2026, 12, 9), preview.LastBookableDate);
        Assert.Equal(new DateOnly(2026, 11, 26), preview.SampleDate);
        Assert.Equal([BookingSlot.FullDay, BookingSlot.Morning, BookingSlot.Afternoon], preview.Slots.Select(s => s.Slot));

        var fullDay = preview.Slots[0];
        Assert.Equal(new TimeOnly(8, 0), fullDay.LocalStart);
        Assert.Equal(new TimeOnly(17, 0), fullDay.LocalEnd);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 7, 0, 0, TimeSpan.Zero), fullDay.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 16, 0, 0, TimeSpan.Zero), fullDay.EndUtc);
        Assert.All(preview.Slots, s => Assert.Empty(s.Problems));
        Assert.Equal(new TimeOnly(12, 0), preview.Slots[2].LocalStart);
    }

    [Fact]
    public void Build_SkipsWeekend_WhenWeekendsAreNotAllowed()
    {
        // Friday 2026-11-27 12:00 UTC → next bookable workday is Monday 2026-11-30.
        var preview = PolicyPreview.Build(BookingPolicy.CreateGlobalDefault(), Stockholm, new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 11, 30), preview.SampleDate);
    }

    [Fact]
    public void Build_UsesSaturday_WhenWeekendsAreAllowed()
    {
        var policy = BookingPolicy.CreateGlobalDefault(BookingPolicySettings.Default with { AllowWeekends = true });

        var preview = PolicyPreview.Build(policy, Stockholm, new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 11, 28), preview.SampleDate);
    }

    [Fact]
    public void Build_HasNoSampleDate_WhenOnlyWeekendDaysAreInTheWindow()
    {
        // Saturday, "today only", weekends not allowed → nothing can be booked.
        var policy = BookingPolicy.CreateGlobalDefault(BookingPolicySettings.Default with { MaxDaysAhead = 0 });

        var preview = PolicyPreview.Build(policy, Stockholm, new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));

        Assert.Null(preview.SampleDate);
        Assert.Empty(preview.Slots);
    }

    [Fact]
    public void Build_FlagsSlotsThePolicyItselfRejects()
    {
        // 4 h max: a 9 h full day can never be booked; the custom range (whole workday) is not flagged.
        var policy = BookingPolicy.CreateGlobalDefault(BookingPolicySettings.Default with
        {
            AllowedModes = BookingModes.All,
            MaxDuration = TimeSpan.FromHours(4),
        });

        var preview = PolicyPreview.Build(policy, Stockholm, Now);

        var fullDay = Assert.Single(preview.Slots, s => s.Slot == BookingSlot.FullDay);
        Assert.Contains(fullDay.Problems, p => p.Contains("at most 4 h", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(preview.Slots, s => s.Slot == BookingSlot.Morning).Problems);
        Assert.Empty(Assert.Single(preview.Slots, s => s.Slot == BookingSlot.Custom).Problems);
    }

    [Fact]
    public void Build_UsesSiteTimeZone_ForTodayAndUtcConversion()
    {
        var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        // 2026-11-26 03:00 UTC is still 2026-11-25 (22:00) in New York.
        var preview = PolicyPreview.Build(BookingPolicy.CreateGlobalDefault(), newYork, new DateTimeOffset(2026, 11, 26, 3, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 11, 25), preview.TodayLocal);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 13, 0, 0, TimeSpan.Zero), preview.Slots[0].StartUtc); // 08:00 EST
    }
}
