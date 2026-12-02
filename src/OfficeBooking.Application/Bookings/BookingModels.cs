using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Bookings;

/// <summary>Outcome of a booking command; the UI maps it to a message or a status code.</summary>
public enum BookingOutcome
{
    Success,

    /// <summary>The booking, desk or target user does not exist.</summary>
    NotFound,

    /// <summary>The user may not act on this booking (not the owner and not a manager of the site) or for this user.</summary>
    Forbidden,

    /// <summary>The desk (or a location above it) is inactive or not bookable, or the target user is deactivated.</summary>
    Unavailable,

    /// <summary>The booking policy rejects the request; see <see cref="BookingResult.Violations"/>.</summary>
    PolicyViolation,

    /// <summary>Another active booking overlaps (desk or user); see <see cref="BookingResult.ConflictKind"/>.</summary>
    Conflict,

    /// <summary>The booking was changed by someone else since it was loaded (stale row version).</summary>
    Concurrency,

    /// <summary>The booking is no longer active or has already ended.</summary>
    InvalidState,

    /// <summary>
    /// The day is a public holiday or closure day of the site (T33, ADR-063) and the request did not confirm booking it
    /// anyway; see <see cref="BookingResult.Holiday"/>. Repeat with the confirmation to book.
    /// </summary>
    HolidayNotConfirmed,
}

/// <summary>
/// Result of a booking command. <see cref="Message"/> is a user-facing (English) text for every failure;
/// <see cref="Booking"/> is set on success.
/// </summary>
public sealed class BookingResult
{
    private BookingResult(
        BookingOutcome outcome,
        string? message = null,
        BookingSummary? booking = null,
        IReadOnlyList<PolicyViolation>? violations = null,
        BookingConflictKind? conflictKind = null,
        string? holiday = null)
    {
        Outcome = outcome;
        Message = message;
        Booking = booking;
        Violations = violations ?? [];
        ConflictKind = conflictKind;
        Holiday = holiday;
    }

    public BookingOutcome Outcome { get; }

    public bool Succeeded => Outcome == BookingOutcome.Success;

    public string? Message { get; }

    public BookingSummary? Booking { get; }

    public IReadOnlyList<PolicyViolation> Violations { get; }

    public BookingConflictKind? ConflictKind { get; }

    /// <summary>Name of the holiday that needs a confirmation (<see cref="BookingOutcome.HolidayNotConfirmed"/>).</summary>
    public string? Holiday { get; }

    public static BookingResult Ok(BookingSummary booking) => new(BookingOutcome.Success, booking: booking);

    public static BookingResult NotFound(string message) => new(BookingOutcome.NotFound, message);

    public static BookingResult Forbidden(string message) => new(BookingOutcome.Forbidden, message);

    public static BookingResult Unavailable(string message) => new(BookingOutcome.Unavailable, message);

    public static BookingResult PolicyViolation(IReadOnlyList<PolicyViolation> violations) =>
        new(BookingOutcome.PolicyViolation, string.Join(" ", violations.Select(v => v.Message)), violations: violations);

    /// <summary>Overlap; <paramref name="forSelf"/> picks "you" or "the user" for a user conflict.</summary>
    public static BookingResult Conflict(BookingConflictKind kind, bool forSelf) => new(
        BookingOutcome.Conflict,
        kind switch
        {
            BookingConflictKind.Desk => DeskAlreadyBooked,
            _ when forSelf => "You already have a booking that overlaps the selected time.",
            _ => "The user already has a booking that overlaps the selected time.",
        },
        conflictKind: kind);

    public static BookingResult Concurrency() =>
        new(BookingOutcome.Concurrency, "The booking was changed by someone else. Reload and try again.");

    public static BookingResult InvalidState(string message) => new(BookingOutcome.InvalidState, message);

    /// <summary>The day is a holiday/closure day of the site and booking it was not confirmed (T33).</summary>
    public static BookingResult HolidayNotConfirmed(DateOnly date, string holiday) => new(
        BookingOutcome.HolidayNotConfirmed,
        $"{date.ToString("ddd d MMM", System.Globalization.CultureInfo.InvariantCulture)} is {holiday} – the office is normally closed. " +
        "Confirm that you want to book it anyway.",
        holiday: holiday);

    /// <summary>Message for a desk overlap (requirement example: "Desk already booked").</summary>
    public const string DeskAlreadyBooked = "Desk already booked for the selected time.";
}

/// <summary>A new booking: a desk and a slot in the desk's site local time.</summary>
/// <param name="DeskId">Desk to book.</param>
/// <param name="Request">Slot in the site's local time.</param>
/// <param name="ForUserId">
/// Book for another user (Power Users / Site Managers / Site Admins of the desk's site, Global Admins). <c>null</c> = the signed-in user.
/// With <paramref name="Guest"/> this is the guest's host.
/// </param>
/// <param name="Guest">
/// Book for an external guest (ADR-048, managers of the desk's site only); the booking belongs to the host
/// (<paramref name="ForUserId"/> or the signed-in user). <c>null</c> = an ordinary booking.
/// </param>
/// <param name="ConfirmHoliday">
/// The user confirmed booking a public holiday or closure day of the site (T33, ADR-063). Without it such a day fails
/// with <see cref="BookingOutcome.HolidayNotConfirmed"/>.
/// </param>
public sealed record CreateBookingInput(
    Guid DeskId, BookingRequest Request, Guid? ForUserId = null, GuestInput? Guest = null, bool ConfirmHoliday = false);

/// <summary>An external guest without a domain account: free-text name and optional company (ADR-048).</summary>
public sealed record GuestInput(string Name, string? Company = null);

/// <summary>Moves a booking to a (possibly different) desk and slot.</summary>
/// <param name="DeskId">Target desk (may be the current one).</param>
/// <param name="Request">New slot in the target desk's site local time.</param>
/// <param name="RowVersion">Row version the change is based on (<see cref="BookingSummary.RowVersion"/>); <c>null</c> = no check.</param>
/// <param name="ConfirmHoliday">
/// The user confirmed moving the booking to a public holiday or closure day (T33). Not needed when the booking already
/// is on that day at the same site.
/// </param>
public sealed record RescheduleBookingInput(Guid DeskId, BookingRequest Request, string? RowVersion = null, bool ConfirmHoliday = false);

/// <summary>A booking as returned by the commands, with times in UTC and in the site's local time.</summary>
public sealed record BookingSummary(
    Guid Id,
    Guid DeskId,
    string DeskCode,
    Guid SiteId,
    string TimeZoneId,
    Guid UserId,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    DateTime StartLocal,
    DateTime EndLocal,
    BookingStatus Status,
    string RowVersion,
    string? GuestName = null);
