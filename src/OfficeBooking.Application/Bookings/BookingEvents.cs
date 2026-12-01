using System.Text.Json;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Integration;

namespace OfficeBooking.Application.Bookings;

/// <summary>
/// Outbox messages for bookings (ADR-033). Written in the same SaveChanges as the booking change; a future dispatcher
/// forwards them (Outlook/Graph, Teams). The payload is a stable, versioned contract – add fields, never rename.
/// </summary>
public static class BookingEvents
{
    public const string Created = "BookingCreated";
    public const string Cancelled = "BookingCancelled";
    public const string Rescheduled = "BookingRescheduled";

    /// <summary>Payload schema version.</summary>
    public const int Version = 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IntegrationOutboxMessage Create(string type, Booking booking, Guid siteId, Guid actorUserId, DateTimeOffset occurredAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(booking);

        var payload = new BookingEventPayload(
            Version, booking.Id, booking.DeskId, siteId, booking.UserId, booking.StartUtc, booking.EndUtc, booking.Status.ToString(), actorUserId, booking.IsGuest);
        return IntegrationOutboxMessage.Create(type, JsonSerializer.Serialize(payload, JsonOptions), occurredAt);
    }

    /// <summary>Reads a payload written by <see cref="Create"/>.</summary>
    public static BookingEventPayload? Read(string json) => JsonSerializer.Deserialize<BookingEventPayload>(json, JsonOptions);
}

/// <summary>
/// JSON payload of a booking outbox message (camelCase). <c>IsGuest</c> (ADR-048): a booking for an external guest hosted
/// by <c>UserId</c> – the guest's name is personal data and is not part of the payload.
/// </summary>
public sealed record BookingEventPayload(
    int Version,
    Guid BookingId,
    Guid DeskId,
    Guid SiteId,
    Guid UserId,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    string Status,
    Guid ActorUserId,
    bool IsGuest = false);
