namespace OfficeBooking.Domain.Policies;

/// <summary>
/// What a user asks to book, expressed in the <b>site's local time</b>.
/// <paramref name="Start"/>/<paramref name="End"/> are only used for <see cref="BookingSlot.Custom"/>.
/// </summary>
public sealed record BookingRequest(BookingSlot Slot, DateOnly Date, TimeOnly? Start = null, TimeOnly? End = null)
{
    public static BookingRequest FullDay(DateOnly date) => new(BookingSlot.FullDay, date);

    public static BookingRequest Morning(DateOnly date) => new(BookingSlot.Morning, date);

    public static BookingRequest Afternoon(DateOnly date) => new(BookingSlot.Afternoon, date);

    public static BookingRequest Custom(DateOnly date, TimeOnly start, TimeOnly end) => new(BookingSlot.Custom, date, start, end);
}
