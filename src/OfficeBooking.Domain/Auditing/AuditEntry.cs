namespace OfficeBooking.Domain.Auditing;

/// <summary>
/// Append-only record of a change to an <see cref="Common.IAudited"/> entity, written by the audit
/// SaveChanges interceptor in the same transaction as the change (ADR-010).
/// </summary>
public sealed class AuditEntry
{
    public const int UsernameMaxLength = 256;
    public const int EntityTypeMaxLength = 100;
    public const int EntityIdMaxLength = 100;
    public const int ActionMaxLength = 64;
    public const int CorrelationIdMaxLength = 128;

    /// <summary>Database-generated sequence (high-volume, append-only table).</summary>
    public long Id { get; private set; }

    public required DateTimeOffset Timestamp { get; init; }

    public Guid? UserId { get; init; }

    /// <summary><c>DOMAIN\name</c> of the acting user, or <c>system</c> for background jobs.</summary>
    public required string Username { get; init; }

    /// <summary>CLR type name of the entity (e.g. <c>Desk</c>).</summary>
    public required string EntityType { get; init; }

    public required string EntityId { get; init; }

    /// <summary><see cref="AuditActions"/> value or a domain-specific action such as <c>BookingCancelled</c>.</summary>
    public required string Action { get; init; }

    /// <summary>JSON (jsonb) of the previous values; changed properties only for updates.</summary>
    public string? OldValues { get; init; }

    /// <summary>JSON (jsonb) of the new values; changed properties only for updates.</summary>
    public string? NewValues { get; init; }

    public Guid? SiteId { get; init; }

    public string? CorrelationId { get; init; }
}

/// <summary>Values of <see cref="AuditEntry.Action"/>: generic actions plus domain-specific names chosen by the interceptor.</summary>
public static class AuditActions
{
    public const string Created = "Created";
    public const string Modified = "Modified";
    public const string Deleted = "Deleted";

    /// <summary>A soft-deletable entity was deactivated (<c>IsActive</c> true → false).</summary>
    public const string Deactivated = "Deactivated";

    /// <summary>A soft-deletable entity was reactivated (<c>IsActive</c> false → true).</summary>
    public const string Reactivated = "Reactivated";

    /// <summary>A booking's status changed to cancelled.</summary>
    public const string BookingCancelled = "BookingCancelled";

    /// <summary>A booking moved to another desk and/or interval.</summary>
    public const string BookingRescheduled = "BookingRescheduled";

    /// <summary>A guest booking's name/company were removed by the retention job; the old values are not recorded.</summary>
    public const string GuestAnonymized = "GuestAnonymized";

    /// <summary>A monthly report CSV was downloaded (T29, ADR-055) – not an entity change; written by the report service.</summary>
    public const string ReportExported = "ReportExported";

    /// <summary>A monthly report page was opened (T29, ADR-055) – counts as a download (print / save as PDF in the browser).</summary>
    public const string ReportViewed = "ReportViewed";
}
