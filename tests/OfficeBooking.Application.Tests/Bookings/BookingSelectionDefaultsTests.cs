using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Tests.Bookings;

/// <summary>Defaults of the booking form (T15): <see cref="DeskAvailabilityQueries.Normalize"/> and <see cref="DeskAvailabilityQueries.OptionsFor"/>.</summary>
public class BookingSelectionDefaultsTests
{
    /// <summary>Wednesday 2027-03-03 10:00 site local time.</summary>
    private static readonly DateTime Now = new(2027, 3, 3, 10, 0, 0);

    private static readonly BookingPolicySettings Settings = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 14, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: false, CancellationCutoff: null);

    [Fact]
    public void Options_ListAllowedSlotsInFixedOrder_AndTheBookableRange()
    {
        var options = Options(Settings with { AllowedModes = BookingModes.Custom | BookingModes.HalfDay });

        Assert.Equal([BookingSlot.Morning, BookingSlot.Afternoon, BookingSlot.Custom], options.Slots);
        Assert.Equal(new DateOnly(2027, 3, 3), options.Today);
        Assert.Equal(new DateOnly(2027, 3, 17), options.LastDate);
    }

    [Fact]
    public void EmptySelection_IsTodayFullDay()
    {
        var request = Normalize(new BookingSelection(), Settings, Now);

        Assert.Equal(BookingRequest.FullDay(new DateOnly(2027, 3, 3)), request);
    }

    [Fact]
    public void AfterWorkdayOnFriday_DefaultsToMonday_UnlessWeekendsAreAllowed()
    {
        var fridayEvening = new DateTime(2027, 3, 5, 17, 30, 0);

        Assert.Equal(new DateOnly(2027, 3, 8), Normalize(new BookingSelection(), Settings, fridayEvening).Date);
        Assert.Equal(new DateOnly(2027, 3, 6), Normalize(new BookingSelection(), Settings with { AllowWeekends = true }, fridayEvening).Date);
    }

    [Fact]
    public void DisallowedSlot_BecomesFirstAllowedSlot()
    {
        var request = Normalize(new BookingSelection(Slot: BookingSlot.FullDay), Settings with { AllowedModes = BookingModes.HalfDay }, Now);

        Assert.Equal(BookingSlot.Morning, request.Slot);
    }

    [Fact]
    public void CustomWithoutTimes_IsTheWorkday_CappedAtMaxDuration()
    {
        var plain = Normalize(new BookingSelection(Slot: BookingSlot.Custom), Settings, Now);
        Assert.Equal((new TimeOnly(8, 0), new TimeOnly(17, 0)), (plain.Start!.Value, plain.End!.Value));

        var capped = Normalize(new BookingSelection(Slot: BookingSlot.Custom), Settings with { MaxDuration = TimeSpan.FromHours(4) }, Now);
        Assert.Equal(new TimeOnly(12, 0), capped.End);
    }

    [Fact]
    public void CustomWithTimes_KeepsThem_AndOtherSlotsDropThem()
    {
        var custom = Normalize(new BookingSelection(new DateOnly(2027, 3, 4), BookingSlot.Custom, new TimeOnly(9, 30), new TimeOnly(11, 0)), Settings, Now);
        Assert.Equal(BookingRequest.Custom(new DateOnly(2027, 3, 4), new TimeOnly(9, 30), new TimeOnly(11, 0)), custom);

        var morning = Normalize(new BookingSelection(new DateOnly(2027, 3, 4), BookingSlot.Morning, new TimeOnly(9, 30), new TimeOnly(11, 0)), Settings, Now);
        Assert.Equal(BookingRequest.Morning(new DateOnly(2027, 3, 4)), morning);
    }

    [Fact]
    public void DateOutsideThePolicyRange_IsKept_SoThePolicyCanExplainIt_ButAbsurdDatesFallBack()
    {
        Assert.Equal(new DateOnly(2027, 4, 30), Normalize(new BookingSelection(new DateOnly(2027, 4, 30)), Settings, Now).Date);
        Assert.Equal(new DateOnly(2027, 3, 3), Normalize(new BookingSelection(new DateOnly(1, 1, 1)), Settings, Now).Date);
        Assert.Equal(new DateOnly(2027, 3, 3), Normalize(new BookingSelection(new DateOnly(9999, 12, 31)), Settings, Now).Date);
    }

    private static BookingOptions Options(BookingPolicySettings settings) =>
        DeskAvailabilityQueries.OptionsFor(BookingPolicy.CreateGlobalDefault(settings), Now);

    private static BookingRequest Normalize(BookingSelection selection, BookingPolicySettings settings, DateTime nowLocal)
    {
        var policy = BookingPolicy.CreateGlobalDefault(settings);
        return DeskAvailabilityQueries.Normalize(selection, policy, DeskAvailabilityQueries.OptionsFor(policy, nowLocal), nowLocal);
    }
}
