using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Reports;

/// <summary>Outcome of the last attempt to e-mail a monthly report link.</summary>
public enum ReportMailStatus
{
    /// <summary>The SMTP server accepted the e-mail.</summary>
    Sent = 1,

    /// <summary>The last attempt failed; retried until the attempts or the catch-up window run out.</summary>
    Failed = 2,

    /// <summary>
    /// Not sent and not retried: the recipient has no e-mail address, is deactivated or may no longer open the report.
    /// </summary>
    Skipped = 3,
}

/// <summary>
/// Send log of the monthly report e-mail (T30, ADR-056): one row per recipient, site and report month. It makes the job
/// idempotent (a sent link is never sent again) and drives the retries. Not an audited entity – a technical log, like
/// the outbox; the e-mail holds no report data.
/// </summary>
public sealed class ReportMailDelivery : Entity
{
    public const int LastErrorMaxLength = 1000;

    private ReportMailDelivery()
    {
    }

    public Guid UserId { get; private set; }

    public Guid SiteId { get; private set; }

    /// <summary>First day of the report month (site-local calendar).</summary>
    public DateOnly Month { get; private set; }

    public ReportMailStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset LastAttemptAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    /// <summary>
    /// Short reason of the last failure or skip (exception type and message, never the recipient address).
    /// </summary>
    public string? LastError { get; private set; }

    public static ReportMailDelivery Create(Guid userId, Guid siteId, DateOnly month)
    {
        if (month.Day != 1)
        {
            throw new DomainValidationException("ReportMail.Month", $"{nameof(Month)} must be the first day of a month.");
        }

        return new()
        {
            UserId = Guard.NotEmpty(userId, nameof(UserId)),
            SiteId = Guard.NotEmpty(siteId, nameof(SiteId)),
            Month = month,
        };
    }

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
        var message = error ?? string.Empty;
        LastError = message.Length > LastErrorMaxLength ? message[..LastErrorMaxLength] : message;
    }

    /// <summary>Records that the link is not sent this month (see <see cref="ReportMailStatus.Skipped"/>).</summary>
    public void MarkSkipped(DateTimeOffset now, string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        LastAttemptAt = now.ToUniversalTime();
        Status = ReportMailStatus.Skipped;
        LastError = reason.Length > LastErrorMaxLength ? reason[..LastErrorMaxLength] : reason;
    }

    /// <summary>
    /// Whether another attempt is due: failed before, fewer than <paramref name="maxAttempts"/> attempts, and the last one
    /// at least <paramref name="retryDelay"/> ago.
    /// </summary>
    public bool IsRetryDue(DateTimeOffset now, int maxAttempts, TimeSpan retryDelay) =>
        Status == ReportMailStatus.Failed && Attempts < maxAttempts && now - LastAttemptAt >= retryDelay;
}
