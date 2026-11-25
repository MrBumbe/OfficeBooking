using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Bookings;

/// <summary>Which overlap rule a booking violates.</summary>
public enum BookingConflictKind
{
    /// <summary>The desk already has an active booking in (part of) the interval.</summary>
    Desk = 0,

    /// <summary>The user already has an active booking (any desk) in (part of) the interval.</summary>
    User = 1,
}

/// <summary>
/// An active booking overlaps another active booking for the same desk or user. Thrown by the application
/// pre-check and by the persistence layer when the database exclusion constraint rejects the change.
/// </summary>
public sealed class BookingConflictException : DomainException
{
    public BookingConflictException(BookingConflictKind kind, Exception? innerException = null)
        : base(CodeFor(kind), MessageFor(kind), innerException)
    {
        Kind = kind;
    }

    public BookingConflictKind Kind { get; }

    private static string CodeFor(BookingConflictKind kind) =>
        kind == BookingConflictKind.Desk ? "Booking.DeskConflict" : "Booking.UserConflict";

    private static string MessageFor(BookingConflictKind kind) => kind == BookingConflictKind.Desk
        ? "Desk already booked for the selected time."
        : "You already have a booking that overlaps the selected time.";
}
