namespace OfficeBooking.Domain.Bookings;

/// <summary>
/// Booking lifecycle state. Stored as text; the DB exclusion constraints only consider <see cref="Active"/> rows.
/// </summary>
public enum BookingStatus
{
    Active = 0,
    Cancelled = 1,

    /// <summary>Ended normally (set by a future background job).</summary>
    Completed = 2,

    /// <summary>Not checked in on time (future QR check-in / auto-release).</summary>
    NoShow = 3,
}
