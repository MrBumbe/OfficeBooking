namespace OfficeBooking.Domain.Policies;

/// <summary>Reason a booking request or cancellation is rejected by a <see cref="BookingPolicy"/>.</summary>
public enum PolicyViolationCode
{
    ModeNotAllowed,
    DateInPast,
    TooFarAhead,
    WeekendNotAllowed,
    MissingCustomTimes,
    InvalidTimeRange,
    OutsideWorkingHours,

    /// <summary>The local time does not exist in the site's time zone (DST spring-forward gap).</summary>
    InvalidLocalTime,
    AlreadyEnded,
    DurationTooLong,
    TooManyActiveBookings,
    CancellationCutoffPassed,

    /// <summary>The day lies after the user's last day of access to the site (site access grants, T17k).</summary>
    AccessEnded,
}

/// <summary>A single policy rule failure with a user-facing (English) message.</summary>
public sealed record PolicyViolation(PolicyViolationCode Code, string Message);

/// <summary>Result of <see cref="BookingPolicy.Evaluate"/>.</summary>
public sealed class PolicyEvaluation
{
    internal PolicyEvaluation(IReadOnlyList<PolicyViolation> violations, DateTimeOffset? startUtc, DateTimeOffset? endUtc)
    {
        Violations = violations;
        StartUtc = startUtc;
        EndUtc = endUtc;
    }

    public IReadOnlyList<PolicyViolation> Violations { get; }

    /// <summary>Resolved UTC start, or <c>null</c> if the interval could not be resolved.</summary>
    public DateTimeOffset? StartUtc { get; }

    /// <summary>Resolved UTC end, or <c>null</c> if the interval could not be resolved.</summary>
    public DateTimeOffset? EndUtc { get; }

    public bool IsAllowed => Violations.Count == 0 && StartUtc is not null && EndUtc is not null;

    public bool Has(PolicyViolationCode code) => Violations.Any(v => v.Code == code);
}
