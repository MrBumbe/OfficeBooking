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

/// <summary>Generic audit actions. Domain-specific names (e.g. <c>BookingCancelled</c>) are added by the interceptor.</summary>
public static class AuditActions
{
    public const string Created = "Created";
    public const string Modified = "Modified";
    public const string Deleted = "Deleted";
}
