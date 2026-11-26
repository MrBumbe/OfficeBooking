using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Tests.Bookings;

public class BookingRulesTests
{
    private static readonly Guid Alpha = Guid.CreateVersion7();
    private static readonly Guid Beta = Guid.CreateVersion7();
    private static readonly Guid Me = Guid.CreateVersion7();
    private static readonly Guid Someone = Guid.CreateVersion7();

    [Fact]
    public void Owner_MayActOnOwnBooking() =>
        Assert.Equal(BookingActorRole.Owner, BookingAccess.RoleFor(new Scope(), Me, Me, Alpha));

    [Fact]
    public void RegularUser_MayNotActOnSomeoneElsesBooking() =>
        Assert.Equal(BookingActorRole.None, BookingAccess.RoleFor(new Scope(), Me, Someone, Alpha));

    [Fact]
    public void SiteManager_ManagesBookingsOfOwnSiteOnly()
    {
        var scope = new Scope(managed: [Alpha]);

        Assert.Equal(BookingActorRole.Manager, BookingAccess.RoleFor(scope, Me, Someone, Alpha));
        Assert.Equal(BookingActorRole.None, BookingAccess.RoleFor(scope, Me, Someone, Beta));
    }

    [Fact]
    public void SiteAdmin_ManagesBookingsOfOwnSiteOnly()
    {
        var scope = new Scope(administered: [Alpha]);

        Assert.Equal(BookingActorRole.Manager, BookingAccess.RoleFor(scope, Me, Someone, Alpha));
        Assert.Equal(BookingActorRole.None, BookingAccess.RoleFor(scope, Me, Someone, Beta));
    }

    [Fact]
    public void GlobalAdmin_ManagesEveryBooking() =>
        Assert.Equal(BookingActorRole.Manager, BookingAccess.RoleFor(new Scope(globalAdmin: true), Me, Someone, Beta));

    [Fact]
    public void Manager_ActingOnOwnBooking_IsManager() =>
        Assert.Equal(BookingActorRole.Manager, BookingAccess.RoleFor(new Scope(managed: [Alpha]), Me, Me, Alpha));

    [Fact]
    public void EmptyActorId_IsNeverOwner() =>
        Assert.Equal(BookingActorRole.None, BookingAccess.RoleFor(new Scope(), Guid.Empty, Guid.Empty, Alpha));

    [Fact]
    public void OutboxPayload_RoundTripsAsCamelCaseJson()
    {
        var now = new DateTimeOffset(2027, 3, 1, 7, 0, 0, TimeSpan.Zero);
        var booking = Booking.Create(Guid.CreateVersion7(), Someone, now.AddDays(1), now.AddDays(1).AddHours(9), now);

        var message = BookingEvents.Create(BookingEvents.Created, booking, Alpha, Me, now);

        Assert.Equal("BookingCreated", message.Type);
        Assert.Equal(now, message.OccurredAt);
        Assert.Contains("\"bookingId\":", message.Payload, StringComparison.Ordinal);
        var payload = BookingEvents.Read(message.Payload);
        Assert.Equal(
            new BookingEventPayload(1, booking.Id, booking.DeskId, Alpha, Someone, booking.StartUtc, booking.EndUtc, "Active", Me),
            payload);
    }

    [Fact]
    public void ConflictMessages_DependOnKindAndPerspective()
    {
        Assert.Equal(BookingResult.DeskAlreadyBooked, BookingResult.Conflict(BookingConflictKind.Desk, forSelf: true).Message);
        Assert.StartsWith("You already", BookingResult.Conflict(BookingConflictKind.User, forSelf: true).Message, StringComparison.Ordinal);
        Assert.StartsWith("The user already", BookingResult.Conflict(BookingConflictKind.User, forSelf: false).Message, StringComparison.Ordinal);
        Assert.Equal(BookingOutcome.Conflict, BookingResult.Conflict(BookingConflictKind.Desk, true).Outcome);
    }

    [Fact]
    public void PolicyViolationResult_JoinsAllMessages()
    {
        var result = BookingResult.PolicyViolation(
        [
            new(PolicyViolationCode.WeekendNotAllowed, "No weekends."),
            new(PolicyViolationCode.TooFarAhead, "Too far."),
        ]);

        Assert.False(result.Succeeded);
        Assert.Equal("No weekends. Too far.", result.Message);
        Assert.Equal(2, result.Violations.Count);
    }

    private sealed class Scope(bool globalAdmin = false, Guid[]? administered = null, Guid[]? managed = null) : IAccessScope
    {
        public bool IsGlobalAdmin { get; } = globalAdmin;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = (administered ?? []).ToHashSet();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = (managed ?? []).ToHashSet();
    }
}
