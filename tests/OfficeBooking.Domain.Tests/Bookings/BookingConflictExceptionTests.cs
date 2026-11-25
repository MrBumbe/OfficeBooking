using OfficeBooking.Domain.Bookings;

namespace OfficeBooking.Domain.Tests.Bookings;

public class BookingConflictExceptionTests
{
    [Theory]
    [InlineData(BookingConflictKind.Desk, "Booking.DeskConflict", "Desk already booked")]
    [InlineData(BookingConflictKind.User, "Booking.UserConflict", "You already have a booking")]
    public void Constructor_SetsKindCodeAndMessage(BookingConflictKind kind, string code, string messageStart)
    {
        var inner = new InvalidOperationException("db");

        var ex = new BookingConflictException(kind, inner);

        Assert.Equal(kind, ex.Kind);
        Assert.Equal(code, ex.Code);
        Assert.StartsWith(messageStart, ex.Message, StringComparison.Ordinal);
        Assert.Same(inner, ex.InnerException);
    }
}
