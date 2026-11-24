using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Integration;

/// <summary>
/// Transactional outbox message (e.g. <c>BookingCreated</c>) for future integrations such as Outlook/Graph
/// and Teams. Written in the same transaction as the business change; dispatched later by a background job.
/// </summary>
public sealed class IntegrationOutboxMessage : Entity
{
    public const int TypeMaxLength = 128;
    public const int LastErrorMaxLength = 2000;

    private IntegrationOutboxMessage()
    {
        Type = null!;
        Payload = null!;
    }

    public string Type { get; private set; }

    /// <summary>JSON (jsonb) payload.</summary>
    public string Payload { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public DateTimeOffset? ProcessedAt { get; private set; }

    public int Attempts { get; private set; }

    public string? LastError { get; private set; }

    public static IntegrationOutboxMessage Create(string type, string payloadJson, DateTimeOffset occurredAt) => new()
    {
        Type = Guard.Required(type, nameof(Type), TypeMaxLength),
        Payload = Guard.Required(payloadJson, nameof(Payload), int.MaxValue),
        OccurredAt = occurredAt.ToUniversalTime(),
    };

    public void MarkProcessed(DateTimeOffset now)
    {
        Attempts++;
        ProcessedAt = now.ToUniversalTime();
        LastError = null;
    }

    public void RecordFailure(string error)
    {
        Attempts++;
        var message = error ?? string.Empty;
        LastError = message.Length > LastErrorMaxLength ? message[..LastErrorMaxLength] : message;
    }
}
