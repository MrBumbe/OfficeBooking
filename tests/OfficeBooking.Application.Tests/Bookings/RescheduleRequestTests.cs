using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Tests.Bookings;

/// <summary>
/// How an existing booking's times are offered on the reschedule page (T16): <see cref="MyBookingsQueries.CurrentRequest"/>.
/// </summary>
public class RescheduleRequestTests
{
    private static readonly DateOnly Day = new(2027, 3, 3);

    private static readonly BookingPolicySettings Settings = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 14, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: false, CancellationCutoff: null);

    [Theory]
    [InlineData(8, 17, BookingSlot.FullDay)]
    [InlineData(8, 12, BookingSlot.Morning)]
    [InlineData(12, 17, BookingSlot.Afternoon)]
    public void TimesOfANamedSlot_GiveThatSlot(int from, int to, BookingSlot expected)
    {
        var request = Current(Settings, from, to);

        Assert.Equal(new BookingRequest(expected, Day), request);
    }

    [Fact]
    public void OtherTimes_GiveCustomTimes()
    {
        var request = Current(Settings, 9, 11);

        Assert.Equal(BookingRequest.Custom(Day, new TimeOnly(9, 0), new TimeOnly(11, 0)), request);
    }

    [Fact]
    public void SlotNoLongerAllowed_FallsBackToCustom_OrTheFirstAllowedSlot()
    {
        // Policy changed after booking: full day is gone, custom allowed → the same times as custom.
        Assert.Equal(
            BookingRequest.Custom(Day, new TimeOnly(8, 0), new TimeOnly(17, 0)),
            Current(Settings with { AllowedModes = BookingModes.HalfDay | BookingModes.Custom }, 8, 17));

        // Only half days allowed → first allowed slot of the same date.
        Assert.Equal(BookingRequest.Morning(Day), Current(Settings with { AllowedModes = BookingModes.HalfDay }, 9, 11));
    }

    [Fact]
    public void WorkdayChangedSinceBooking_IsCustomWhenAllowed()
    {
        var request = Current(Settings with { WorkdayStart = new TimeOnly(7, 0) }, 8, 17);

        Assert.Equal(BookingSlot.Custom, request.Slot);
    }

    private static BookingRequest Current(BookingPolicySettings settings, int fromHour, int toHour) =>
        MyBookingsQueries.CurrentRequest(
            BookingPolicy.CreateGlobalDefault(settings),
            Day.ToDateTime(new TimeOnly(fromHour, 0)),
            Day.ToDateTime(new TimeOnly(toHour, 0)));
}
