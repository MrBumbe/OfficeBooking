using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Policies;

/// <summary>
/// Booking rules. One global default (<see cref="SiteId"/> = <c>null</c>) plus optional full per-site overrides;
/// the effective policy for a site is its override if present, otherwise the global default.
/// </summary>
public sealed class BookingPolicy : AuditableEntity, IAudited
{
    private BookingPolicy()
    {
    }

    /// <summary>Site this policy overrides, or <c>null</c> for the global default.</summary>
    public Guid? SiteId { get; private set; }

    public bool IsGlobalDefault => SiteId is null;

    public BookingModes AllowedModes { get; private set; }

    public TimeOnly WorkdayStart { get; private set; }

    public TimeOnly WorkdayEnd { get; private set; }

    public TimeOnly HalfDaySplit { get; private set; }

    public int MaxDaysAhead { get; private set; }

    public TimeSpan? MaxDuration { get; private set; }

    public int? MaxActiveBookingsPerUser { get; private set; }

    public bool AllowWeekends { get; private set; }

    public TimeSpan? CancellationCutoff { get; private set; }

    public bool CheckInRequired { get; private set; }

    public int? AutoReleaseMinutes { get; private set; }

    public BookingPolicySettings Settings => new(
        AllowedModes, WorkdayStart, WorkdayEnd, HalfDaySplit, MaxDaysAhead, MaxDuration,
        MaxActiveBookingsPerUser, AllowWeekends, CancellationCutoff, CheckInRequired, AutoReleaseMinutes);

    public static BookingPolicy CreateGlobalDefault(BookingPolicySettings? settings = null)
    {
        var policy = new BookingPolicy();
        policy.Update(settings ?? BookingPolicySettings.Default);
        return policy;
    }

    public static BookingPolicy CreateForSite(Guid siteId, BookingPolicySettings settings)
    {
        var policy = new BookingPolicy { SiteId = Guard.NotEmpty(siteId, nameof(SiteId)) };
        policy.Update(settings);
        return policy;
    }

    public void Update(BookingPolicySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        AllowedModes = settings.AllowedModes;
        WorkdayStart = settings.WorkdayStart;
        WorkdayEnd = settings.WorkdayEnd;
        HalfDaySplit = settings.HalfDaySplit;
        MaxDaysAhead = settings.MaxDaysAhead;
        MaxDuration = settings.MaxDuration;
        MaxActiveBookingsPerUser = settings.MaxActiveBookingsPerUser;
        AllowWeekends = settings.AllowWeekends;
        CancellationCutoff = settings.CancellationCutoff;
        CheckInRequired = settings.CheckInRequired;
        AutoReleaseMinutes = settings.AutoReleaseMinutes;
    }

    public bool IsSlotAllowed(BookingSlot slot) => slot switch
    {
        BookingSlot.FullDay => AllowedModes.HasFlag(BookingModes.FullDay),
        BookingSlot.Morning or BookingSlot.Afternoon => AllowedModes.HasFlag(BookingModes.HalfDay),
        BookingSlot.Custom => AllowedModes.HasFlag(BookingModes.Custom),
        _ => false,
    };

    /// <summary>
    /// Evaluates a booking request and resolves it to a UTC interval using the site's time zone.
    /// All violations are collected (not just the first).
    /// </summary>
    /// <param name="request">Requested slot in site local time.</param>
    /// <param name="siteTimeZone">Time zone of the desk's site.</param>
    /// <param name="nowUtc">Current time (from <see cref="IClock"/>).</param>
    /// <param name="activeBookingsForUser">The user's current upcoming active bookings (excluding the one being rescheduled).</param>
    /// <remarks>
    /// Local times inside a DST gap are rejected (<see cref="PolicyViolationCode.InvalidLocalTime"/>); ambiguous
    /// local times (DST fall-back) are interpreted as standard time. Durations are measured in elapsed time.
    /// </remarks>
    public PolicyEvaluation Evaluate(BookingRequest request, TimeZoneInfo siteTimeZone, DateTimeOffset nowUtc, int activeBookingsForUser)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(siteTimeZone);

        var violations = new List<PolicyViolation>();

        if (!IsSlotAllowed(request.Slot))
        {
            violations.Add(new(PolicyViolationCode.ModeNotAllowed, $"Booking mode '{request.Slot}' is not allowed at this site."));
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, siteTimeZone).DateTime);
        var dateInPast = request.Date < today;
        if (dateInPast)
        {
            violations.Add(new(PolicyViolationCode.DateInPast, "The date is in the past."));
        }
        else if (request.Date > today.AddDays(MaxDaysAhead))
        {
            violations.Add(new(PolicyViolationCode.TooFarAhead, $"Bookings can be made at most {MaxDaysAhead} days ahead."));
        }

        if (!AllowWeekends && request.Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            violations.Add(new(PolicyViolationCode.WeekendNotAllowed, "Weekends cannot be booked at this site."));
        }

        if (MaxActiveBookingsPerUser is { } max && activeBookingsForUser >= max)
        {
            violations.Add(new(PolicyViolationCode.TooManyActiveBookings, $"You can have at most {max} active bookings."));
        }

        var (start, end) = ResolveLocalTimes(request, violations);
        if (start is null || end is null)
        {
            return new(violations, null, null);
        }

        var startUtc = ToUtc(request.Date, start.Value, siteTimeZone, violations);
        var endUtc = ToUtc(request.Date, end.Value, siteTimeZone, violations);
        if (startUtc is null || endUtc is null)
        {
            return new(violations, null, null);
        }

        if (MaxDuration is { } maxDuration && endUtc - startUtc > maxDuration)
        {
            violations.Add(new(PolicyViolationCode.DurationTooLong, $"Bookings can be at most {FormatDuration(maxDuration)} long."));
        }

        if (!dateInPast && endUtc <= nowUtc)
        {
            violations.Add(new(PolicyViolationCode.AlreadyEnded, "The selected time has already passed."));
        }

        return new(violations, startUtc, endUtc);
    }

    /// <summary>Checks whether <paramref name="booking"/> may be cancelled now under the cancellation cutoff.</summary>
    public IReadOnlyList<PolicyViolation> EvaluateCancellation(Booking booking, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(booking);

        if (CancellationCutoff is { } cutoff && nowUtc > booking.StartUtc - cutoff)
        {
            return [new(PolicyViolationCode.CancellationCutoffPassed, $"Bookings must be cancelled at least {FormatDuration(cutoff)} before they start.")];
        }

        return [];
    }

    private (TimeOnly? Start, TimeOnly? End) ResolveLocalTimes(BookingRequest request, List<PolicyViolation> violations)
    {
        switch (request.Slot)
        {
            case BookingSlot.FullDay:
                return (WorkdayStart, WorkdayEnd);
            case BookingSlot.Morning:
                return (WorkdayStart, HalfDaySplit);
            case BookingSlot.Afternoon:
                return (HalfDaySplit, WorkdayEnd);
            case BookingSlot.Custom:
                if (request.Start is not { } start || request.End is not { } end)
                {
                    violations.Add(new(PolicyViolationCode.MissingCustomTimes, "Start and end time are required."));
                    return (null, null);
                }

                if (start >= end)
                {
                    violations.Add(new(PolicyViolationCode.InvalidTimeRange, "End time must be after start time."));
                    return (null, null);
                }

                if (start < WorkdayStart || end > WorkdayEnd)
                {
                    violations.Add(new(
                        PolicyViolationCode.OutsideWorkingHours,
                        $"Bookings must be within working hours ({WorkdayStart:HH\\:mm}–{WorkdayEnd:HH\\:mm})."));
                }

                return (start, end);
            default:
                violations.Add(new(PolicyViolationCode.ModeNotAllowed, "Unknown booking mode."));
                return (null, null);
        }
    }

    /// <summary>Formats a duration for messages, e.g. <c>4 h</c>, <c>1 h 30 min</c>, <c>45 min</c>.</summary>
    private static string FormatDuration(TimeSpan duration)
    {
        var hours = (int)duration.TotalHours;
        var minutes = duration.Minutes;
        return (hours, minutes) switch
        {
            (0, _) => $"{minutes} min",
            (_, 0) => $"{hours} h",
            _ => $"{hours} h {minutes} min",
        };
    }

    private static DateTimeOffset? ToUtc(DateOnly date, TimeOnly time, TimeZoneInfo zone, List<PolicyViolation> violations)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            violations.Add(new(
                PolicyViolationCode.InvalidLocalTime,
                $"{time:HH\\:mm} does not exist on {date:yyyy-MM-dd} because of a daylight saving time change."));
            return null;
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}
