using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Bookings;

/// <summary>
/// A reservation of a desk by a user for the half-open UTC interval [<see cref="StartUtc"/>, <see cref="EndUtc"/>).
/// Never deleted – cancellation keeps the row as history.
/// </summary>
/// <remarks>
/// Invariants enforced here: start &lt; end, UTC timestamps, state transitions. Policy rules (allowed modes,
/// days ahead, weekends, ...) are evaluated by <see cref="Policies.BookingPolicy"/>; overlap is checked by the
/// application layer and guaranteed by DB exclusion constraints.
/// </remarks>
public sealed class Booking : AuditableEntity, IAudited
{
    public const int ExternalCalendarEventIdMaxLength = 256;

    public const int GuestNameMaxLength = 100;

    public const int GuestCompanyMaxLength = 100;

    /// <summary>Replaces the guest's name once the guest data retention period has passed (T20, ADR-051).</summary>
    public const string AnonymizedGuestName = "(anonymised)";

    private Booking()
    {
    }

    public Guid DeskId { get; private set; }

    /// <summary>
    /// The user the booking belongs to; for a guest booking the internal <b>host</b> who is responsible (ADR-048).
    /// </summary>
    public Guid UserId { get; private set; }

    /// <summary>External guest's name (free text); <c>null</c> for an ordinary booking (ADR-048).</summary>
    public string? GuestName { get; private set; }

    /// <summary>Optional company (or other note) of the guest.</summary>
    public string? GuestCompany { get; private set; }

    /// <summary>A booking for an external guest, hosted by <see cref="UserId"/>. Exempt from the per-user overlap rule.</summary>
    public bool IsGuest => GuestName is not null;

    public DateTimeOffset StartUtc { get; private set; }

    public DateTimeOffset EndUtc { get; private set; }

    public BookingStatus Status { get; private set; }

    /// <summary>Future QR check-in.</summary>
    public DateTimeOffset? CheckedInAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public Guid? CancelledByUserId { get; private set; }

    /// <summary>Outlook/Graph event id once calendar sync exists.</summary>
    public string? ExternalCalendarEventId { get; private set; }

    /// <summary>
    /// The booking is on a public holiday or closure day of its site and that was accepted (T34, ADR-063): the booker
    /// confirmed "Book anyway", or an administrator kept the booking after the day became a holiday. An active upcoming
    /// booking on such a day without this flag is shown to the site's administrators.
    /// </summary>
    public bool HolidayConfirmed { get; private set; }

    public bool IsActive => Status == BookingStatus.Active;

    public TimeSpan Duration => EndUtc - StartUtc;

    /// <summary>Creates an active booking. The interval must be valid and must not already have ended.</summary>
    public static Booking Create(Guid deskId, Guid userId, DateTimeOffset startUtc, DateTimeOffset endUtc, DateTimeOffset now)
    {
        var booking = new Booking
        {
            DeskId = Guard.NotEmpty(deskId, nameof(DeskId)),
            UserId = Guard.NotEmpty(userId, nameof(UserId)),
            Status = BookingStatus.Active,
        };
        booking.SetInterval(startUtc, endUtc, now);
        return booking;
    }

    /// <summary>
    /// Creates an active booking for an external guest (no domain account) hosted by <paramref name="hostUserId"/>.
    /// </summary>
    public static Booking CreateForGuest(
        Guid deskId, Guid hostUserId, string guestName, string? guestCompany, DateTimeOffset startUtc, DateTimeOffset endUtc, DateTimeOffset now)
    {
        var booking = Create(deskId, hostUserId, startUtc, endUtc, now);
        booking.GuestName = Guard.Required(guestName, nameof(GuestName), GuestNameMaxLength);
        booking.GuestCompany = Guard.Optional(guestCompany, nameof(GuestCompany), GuestCompanyMaxLength);
        return booking;
    }

    /// <summary>Cancels the booking. Only active bookings that have not yet ended can be cancelled.</summary>
    public void Cancel(Guid cancelledByUserId, DateTimeOffset now)
    {
        Guard.NotEmpty(cancelledByUserId, nameof(CancelledByUserId));
        EnsureActiveAndNotEnded(now, "cancelled");

        Status = BookingStatus.Cancelled;
        CancelledAt = now.ToUniversalTime();
        CancelledByUserId = cancelledByUserId;
    }

    /// <summary>Moves the booking to a new interval and/or desk. Only active bookings that have not yet ended.</summary>
    public void Reschedule(Guid deskId, DateTimeOffset startUtc, DateTimeOffset endUtc, DateTimeOffset now)
    {
        EnsureActiveAndNotEnded(now, "rescheduled");
        DeskId = Guard.NotEmpty(deskId, nameof(DeskId));
        SetInterval(startUtc, endUtc, now);
    }

    /// <summary>
    /// Sets <see cref="HolidayConfirmed"/>: when the booking is made or moved (whether its day is a holiday the booker
    /// confirmed), or when an administrator keeps it. Only for active bookings that have not ended.
    /// </summary>
    public void SetHolidayConfirmed(bool confirmed, DateTimeOffset now)
    {
        EnsureActiveAndNotEnded(now, "changed");
        HolidayConfirmed = confirmed;
    }

    /// <summary>True for a guest booking whose name and company have been removed (<see cref="AnonymizeGuest"/>).</summary>
    public bool IsGuestAnonymized => GuestName == AnonymizedGuestName && GuestCompany is null;

    /// <summary>
    /// Removes the guest's personal data (name → <see cref="AnonymizedGuestName"/>, company cleared) – retention job,
    /// ADR-051. The booking stays a guest booking (still exempt from the per-user overlap rule). No-op for ordinary bookings.
    /// </summary>
    public void AnonymizeGuest()
    {
        if (!IsGuest)
        {
            return;
        }

        GuestName = AnonymizedGuestName;
        GuestCompany = null;
    }

    public void SetExternalCalendarEventId(string? eventId) =>
        ExternalCalendarEventId = Guard.Optional(eventId, nameof(ExternalCalendarEventId), ExternalCalendarEventIdMaxLength);

    /// <summary>True when the booking interval overlaps [<paramref name="startUtc"/>, <paramref name="endUtc"/>).</summary>
    public bool Overlaps(DateTimeOffset startUtc, DateTimeOffset endUtc) => StartUtc < endUtc && startUtc < EndUtc;

    private void SetInterval(DateTimeOffset startUtc, DateTimeOffset endUtc, DateTimeOffset now)
    {
        var start = startUtc.ToUniversalTime();
        var end = endUtc.ToUniversalTime();

        if (start >= end)
        {
            throw new DomainValidationException("Booking.InvalidInterval", "The booking must end after it starts.");
        }

        if (end <= now)
        {
            throw new DomainValidationException("Booking.InPast", "The booking has already ended.");
        }

        StartUtc = start;
        EndUtc = end;
    }

    private void EnsureActiveAndNotEnded(DateTimeOffset now, string verb)
    {
        if (Status != BookingStatus.Active)
        {
            throw new BusinessRuleException("Booking.NotActive", $"Only active bookings can be {verb} (status: {Status}).");
        }

        if (EndUtc <= now)
        {
            throw new BusinessRuleException("Booking.Ended", $"A booking that has ended cannot be {verb}.");
        }
    }
}
