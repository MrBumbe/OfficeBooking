using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Application.Bookings;

/// <summary>In which capacity the current user acts on a booking.</summary>
public enum BookingActorRole
{
    /// <summary>Not allowed.</summary>
    None,

    /// <summary>The user's own booking; the booking policy applies in full (incl. cancellation cutoff).</summary>
    Owner,

    /// <summary>
    /// Power User / Site Manager / Site Admin of the booking's site or Global Admin (ADR-033/053), or the Group Manager of
    /// a team the owner is in (T27). Booking policy still applies to the new slot, but the cancellation cutoff does not.
    /// </summary>
    Manager,
}

/// <summary>Ownership rules for bookings (SECURITY.md §3, ADR-033).</summary>
public static class BookingAccess
{
    /// <summary>
    /// How <paramref name="actorUserId"/> may act on a booking of <paramref name="ownerUserId"/> on <paramref name="siteId"/>.
    /// Managers win over ownership, so a manager's own bookings are not bound by the cancellation cutoff either. A Group
    /// Manager is manager only of their team members' bookings – their own stay owner bookings.
    /// </summary>
    public static BookingActorRole RoleFor(IAccessScope scope, Guid actorUserId, Guid ownerUserId, Guid siteId)
    {
        ArgumentNullException.ThrowIfNull(scope);

        if (scope.CanManageBookings(siteId) || (ownerUserId != actorUserId && scope.IsTeamMember(siteId, ownerUserId)))
        {
            return BookingActorRole.Manager;
        }

        return actorUserId != Guid.Empty && actorUserId == ownerUserId ? BookingActorRole.Owner : BookingActorRole.None;
    }
}
