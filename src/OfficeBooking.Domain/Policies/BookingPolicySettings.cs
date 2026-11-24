using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Policies;

/// <summary>Configurable values of a <see cref="BookingPolicy"/> (edited on the admin policy page).</summary>
/// <param name="AllowedModes">Booking modes the UI offers.</param>
/// <param name="WorkdayStart">Local start of a workday (site time zone).</param>
/// <param name="WorkdayEnd">Local end of a workday (site time zone); must be after start on the same day.</param>
/// <param name="HalfDaySplit">Local time separating morning and afternoon bookings.</param>
/// <param name="MaxDaysAhead">How many days after today (site local date) a booking may be made. 0 = today only.</param>
/// <param name="MaxDuration">Maximum elapsed length of a booking, or <c>null</c> for no limit.</param>
/// <param name="MaxActiveBookingsPerUser">Maximum upcoming active bookings per user, or <c>null</c> for no limit.</param>
/// <param name="AllowWeekends">Whether Saturday/Sunday (site local date) can be booked.</param>
/// <param name="CancellationCutoff">Minimum notice before start for cancelling, or <c>null</c> to allow until the booking ends.</param>
/// <param name="CheckInRequired">Future QR check-in.</param>
/// <param name="AutoReleaseMinutes">Future: release a booking not checked in after this many minutes.</param>
public sealed record BookingPolicySettings(
    BookingModes AllowedModes,
    TimeOnly WorkdayStart,
    TimeOnly WorkdayEnd,
    TimeOnly HalfDaySplit,
    int MaxDaysAhead,
    TimeSpan? MaxDuration,
    int? MaxActiveBookingsPerUser,
    bool AllowWeekends,
    TimeSpan? CancellationCutoff,
    bool CheckInRequired = false,
    int? AutoReleaseMinutes = null)
{
    public const int MaxDaysAheadLimit = 365;
    public const int MaxActiveBookingsLimit = 1000;

    /// <summary>Initial values for the global default policy on a fresh system (editable by admins).</summary>
    public static BookingPolicySettings Default { get; } = new(
        AllowedModes: BookingModes.FullDay | BookingModes.HalfDay,
        WorkdayStart: new TimeOnly(8, 0),
        WorkdayEnd: new TimeOnly(17, 0),
        HalfDaySplit: new TimeOnly(12, 0),
        MaxDaysAhead: 14,
        MaxDuration: null,
        MaxActiveBookingsPerUser: 10,
        AllowWeekends: false,
        CancellationCutoff: null);

    /// <summary>Throws <see cref="DomainValidationException"/> if the settings are inconsistent.</summary>
    public void Validate()
    {
        if (AllowedModes == BookingModes.None || (AllowedModes & ~BookingModes.All) != 0)
        {
            Fail(nameof(AllowedModes), "At least one valid booking mode must be allowed.");
        }

        if (WorkdayStart >= WorkdayEnd)
        {
            Fail(nameof(WorkdayEnd), "Workday end must be after workday start.");
        }

        if (HalfDaySplit <= WorkdayStart || HalfDaySplit >= WorkdayEnd)
        {
            Fail(nameof(HalfDaySplit), "Half-day split must be between workday start and end.");
        }

        if (MaxDaysAhead is < 0 or > MaxDaysAheadLimit)
        {
            Fail(nameof(MaxDaysAhead), $"Max days ahead must be between 0 and {MaxDaysAheadLimit}.");
        }

        if (MaxDuration is { } duration && (duration <= TimeSpan.Zero || duration > TimeSpan.FromDays(1)))
        {
            Fail(nameof(MaxDuration), "Max duration must be greater than zero and at most 24 hours.");
        }

        if (MaxActiveBookingsPerUser is < 1 or > MaxActiveBookingsLimit)
        {
            Fail(nameof(MaxActiveBookingsPerUser), $"Max active bookings must be between 1 and {MaxActiveBookingsLimit}.");
        }

        if (CancellationCutoff is { } cutoff && (cutoff < TimeSpan.Zero || cutoff > TimeSpan.FromDays(30)))
        {
            Fail(nameof(CancellationCutoff), "Cancellation cutoff must be between 0 and 30 days.");
        }

        if (AutoReleaseMinutes is < 1 or > 1440)
        {
            Fail(nameof(AutoReleaseMinutes), "Auto-release minutes must be between 1 and 1440.");
        }
    }

    private static void Fail(string field, string message) =>
        throw new DomainValidationException($"BookingPolicy.{field}.Invalid", message);
}
