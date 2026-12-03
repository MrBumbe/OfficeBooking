using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Tests.Bookings;

public class BookingTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 10, 6, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = new(2026, 6, 11, 6, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = new(2026, 6, 11, 15, 0, 0, TimeSpan.Zero);
    private static readonly Guid DeskId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    private static Booking NewBooking() => Booking.Create(DeskId, UserId, Start, End, Now);

    [Fact]
    public void Create_ValidInterval_IsActive()
    {
        var booking = NewBooking();

        Assert.Equal(BookingStatus.Active, booking.Status);
        Assert.True(booking.IsActive);
        Assert.Equal(DeskId, booking.DeskId);
        Assert.Equal(UserId, booking.UserId);
        Assert.Equal(TimeSpan.FromHours(9), booking.Duration);
        Assert.NotEqual(Guid.Empty, booking.Id);
    }

    [Fact]
    public void HolidayConfirmed_StartsOff_AndIsSetOnlyOnAChangeableBooking()
    {
        var booking = NewBooking();
        Assert.False(booking.HolidayConfirmed);

        booking.SetHolidayConfirmed(true, Now);
        Assert.True(booking.HolidayConfirmed);
        booking.SetHolidayConfirmed(false, Now);
        Assert.False(booking.HolidayConfirmed);

        Assert.Throws<BusinessRuleException>(() => booking.SetHolidayConfirmed(true, End));
        booking.Cancel(UserId, Now);
        Assert.Throws<BusinessRuleException>(() => booking.SetHolidayConfirmed(true, Now));
        Assert.False(booking.HolidayConfirmed);
    }

    [Fact]
    public void Create_IsNotAGuestBooking()
    {
        var booking = NewBooking();

        Assert.False(booking.IsGuest);
        Assert.Null(booking.GuestName);
        Assert.Null(booking.GuestCompany);
    }

    [Fact]
    public void CreateForGuest_StoresTrimmedGuestAndHost()
    {
        var booking = Booking.CreateForGuest(DeskId, UserId, "  Jane Doe ", " Example Corp ", Start, End, Now);

        Assert.True(booking.IsGuest);
        Assert.Equal("Jane Doe", booking.GuestName);
        Assert.Equal("Example Corp", booking.GuestCompany);
        Assert.Equal(UserId, booking.UserId);
        Assert.Equal(BookingStatus.Active, booking.Status);
    }

    [Fact]
    public void CreateForGuest_BlankCompany_IsNull()
    {
        var booking = Booking.CreateForGuest(DeskId, UserId, "Jane Doe", "  ", Start, End, Now);

        Assert.Null(booking.GuestCompany);
    }

    [Fact]
    public void AnonymizeGuest_ReplacesNameAndClearsCompany_KeepsGuestBooking()
    {
        var booking = Booking.CreateForGuest(DeskId, UserId, "Jane Doe", "Example Corp", Start, End, Now);

        booking.AnonymizeGuest();

        Assert.Equal(Booking.AnonymizedGuestName, booking.GuestName);
        Assert.Null(booking.GuestCompany);
        Assert.True(booking.IsGuest);            // still exempt from the per-user overlap rule
        Assert.True(booking.IsGuestAnonymized);
        Assert.Equal(UserId, booking.UserId);     // host kept
    }

    [Fact]
    public void AnonymizeGuest_OrdinaryBooking_IsUnchanged()
    {
        var booking = Booking.Create(DeskId, UserId, Start, End, Now);

        booking.AnonymizeGuest();

        Assert.False(booking.IsGuest);
        Assert.False(booking.IsGuestAnonymized);
        Assert.Null(booking.GuestName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateForGuest_MissingName_Throws(string name)
    {
        var ex = Assert.Throws<DomainValidationException>(() => Booking.CreateForGuest(DeskId, UserId, name, null, Start, End, Now));
        Assert.Equal("GuestName.Required", ex.Code);
    }

    [Fact]
    public void CreateForGuest_TooLongName_Throws()
    {
        var name = new string('x', Booking.GuestNameMaxLength + 1);

        var ex = Assert.Throws<DomainValidationException>(() => Booking.CreateForGuest(DeskId, UserId, name, null, Start, End, Now));
        Assert.Equal("GuestName.TooLong", ex.Code);
    }

    [Fact]
    public void Reschedule_GuestBooking_KeepsGuest()
    {
        var booking = Booking.CreateForGuest(DeskId, UserId, "Jane Doe", null, Start, End, Now);

        booking.Reschedule(Guid.NewGuid(), Start.AddDays(1), End.AddDays(1), Now);

        Assert.Equal("Jane Doe", booking.GuestName);
    }

    [Fact]
    public void Create_NormalizesTimestampsToUtc()
    {
        var localStart = new DateTimeOffset(2026, 6, 11, 8, 0, 0, TimeSpan.FromHours(2));

        var booking = Booking.Create(DeskId, UserId, localStart, End, Now);

        Assert.Equal(TimeSpan.Zero, booking.StartUtc.Offset);
        Assert.Equal(Start, booking.StartUtc);
    }

    [Fact]
    public void Create_EndBeforeStart_Throws()
    {
        var ex = Assert.Throws<DomainValidationException>(() => Booking.Create(DeskId, UserId, End, Start, Now));
        Assert.Equal("Booking.InvalidInterval", ex.Code);
    }

    [Fact]
    public void Create_EmptyInterval_Throws()
    {
        Assert.Throws<DomainValidationException>(() => Booking.Create(DeskId, UserId, Start, Start, Now));
    }

    [Fact]
    public void Create_AlreadyEnded_Throws()
    {
        var ex = Assert.Throws<DomainValidationException>(() => Booking.Create(DeskId, UserId, Start, End, End));
        Assert.Equal("Booking.InPast", ex.Code);
    }

    [Fact]
    public void Create_StartedButNotEnded_IsAllowed()
    {
        // Booking the rest of today (full-day slot that already started).
        var booking = Booking.Create(DeskId, UserId, Start, End, Start.AddHours(2));

        Assert.True(booking.IsActive);
    }

    [Fact]
    public void Create_EmptyIds_Throw()
    {
        Assert.Throws<DomainValidationException>(() => Booking.Create(Guid.Empty, UserId, Start, End, Now));
        Assert.Throws<DomainValidationException>(() => Booking.Create(DeskId, Guid.Empty, Start, End, Now));
    }

    [Fact]
    public void Cancel_Active_SetsStatusAndStamps()
    {
        var booking = NewBooking();
        var by = Guid.NewGuid();

        booking.Cancel(by, Now);

        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal(Now, booking.CancelledAt);
        Assert.Equal(by, booking.CancelledByUserId);
        Assert.False(booking.IsActive);
    }

    [Fact]
    public void Cancel_AlreadyCancelled_Throws()
    {
        var booking = NewBooking();
        booking.Cancel(UserId, Now);

        var ex = Assert.Throws<BusinessRuleException>(() => booking.Cancel(UserId, Now));
        Assert.Equal("Booking.NotActive", ex.Code);
    }

    [Fact]
    public void Cancel_AfterEnd_Throws()
    {
        var booking = NewBooking();

        var ex = Assert.Throws<BusinessRuleException>(() => booking.Cancel(UserId, End));
        Assert.Equal("Booking.Ended", ex.Code);
    }

    [Fact]
    public void Reschedule_Active_ChangesDeskAndInterval()
    {
        var booking = NewBooking();
        var newDesk = Guid.NewGuid();

        booking.Reschedule(newDesk, Start.AddDays(1), End.AddDays(1), Now);

        Assert.Equal(newDesk, booking.DeskId);
        Assert.Equal(Start.AddDays(1), booking.StartUtc);
        Assert.Equal(End.AddDays(1), booking.EndUtc);
        Assert.True(booking.IsActive);
    }

    [Fact]
    public void Reschedule_Cancelled_Throws()
    {
        var booking = NewBooking();
        booking.Cancel(UserId, Now);

        Assert.Throws<BusinessRuleException>(() => booking.Reschedule(DeskId, Start, End, Now));
    }

    [Fact]
    public void Reschedule_InvalidInterval_ThrowsAndKeepsOriginal()
    {
        var booking = NewBooking();

        Assert.Throws<DomainValidationException>(() => booking.Reschedule(DeskId, End, Start, Now));
        Assert.Equal(Start, booking.StartUtc);
        Assert.Equal(End, booking.EndUtc);
    }

    [Theory]
    [InlineData(-2, -1, false)] // entirely before
    [InlineData(-2, 0, false)]  // touches start – half-open interval, no overlap
    [InlineData(-1, 1, true)]   // overlaps start
    [InlineData(1, 2, true)]    // inside
    [InlineData(9, 10, false)]  // touches end
    [InlineData(-1, 10, true)]  // encloses
    public void Overlaps_UsesHalfOpenIntervals(int startOffsetHours, int endOffsetHours, bool expected)
    {
        var booking = NewBooking();

        Assert.Equal(expected, booking.Overlaps(Start.AddHours(startOffsetHours), Start.AddHours(endOffsetHours)));
    }
}
