using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Reports;

namespace OfficeBooking.Domain.Holidays;

/// <summary>
/// A Global Admin's opt-in to the e-mail that reminds them when next year's holidays are missing from a calendar in use
/// (T33, ADR-063). Whether the user is still a Global Admin is checked when the e-mail is sent. Unsubscribing deletes the
/// row (audited).
/// </summary>
public sealed class HolidayReminderSubscription : AuditableEntity, IAudited
{
    private HolidayReminderSubscription()
    {
    }

    public Guid UserId { get; private set; }

    public static HolidayReminderSubscription Create(Guid userId) => new() { UserId = Guard.NotEmpty(userId, nameof(UserId)) };
}

/// <summary>
/// Send log of the holiday reminder (T33): one row per recipient and missing year – the reminder is sent once per year,
/// failures are retried. A technical log like <see cref="ReportMailDelivery"/>, not audited.
/// </summary>
public sealed class HolidayReminderDelivery : Entity
{
    public const int LastErrorMaxLength = ReportMailDelivery.LastErrorMaxLength;

    private HolidayReminderDelivery()
    {
    }

    public Guid UserId { get; private set; }

    /// <summary>The year whose holidays are missing.</summary>
    public int Year { get; private set; }

    public ReportMailStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset LastAttemptAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    /// <summary>Short reason of the last failure or skip (never the recipient address).</summary>
    public string? LastError { get; private set; }

    public static HolidayReminderDelivery Create(Guid userId, int year) => new()
    {
        UserId = Guard.NotEmpty(userId, nameof(UserId)),
        Year = Guard.Range(year, nameof(Year), HolidayRules.MinYear, HolidayRules.MaxYear),
    };

    public void MarkSent(DateTimeOffset now)
    {
        Attempts++;
        LastAttemptAt = now.ToUniversalTime();
        SentAt = LastAttemptAt;
        Status = ReportMailStatus.Sent;
        LastError = null;
    }

    public void RecordFailure(DateTimeOffset now, string? error)
    {
        Attempts++;
        LastAttemptAt = now.ToUniversalTime();
        Status = ReportMailStatus.Failed;
        LastError = Truncate(error ?? string.Empty);
    }

    public void MarkSkipped(DateTimeOffset now, string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        LastAttemptAt = now.ToUniversalTime();
        Status = ReportMailStatus.Skipped;
        LastError = Truncate(reason);
    }

    /// <summary>Failed before, fewer than <paramref name="maxAttempts"/> attempts, last one at least <paramref name="retryDelay"/> ago.</summary>
    public bool IsRetryDue(DateTimeOffset now, int maxAttempts, TimeSpan retryDelay) =>
        Status == ReportMailStatus.Failed && Attempts < maxAttempts && now - LastAttemptAt >= retryDelay;

    private static string Truncate(string value) => value.Length > LastErrorMaxLength ? value[..LastErrorMaxLength] : value;
}
