using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Application.Bookings;

/// <summary>
/// Privacy rule for "who booked a desk" (T17, owner decision 2026-11-26): names are visible to everyone when the site's
/// <c>ShowBookedBy</c> setting is on (default); when it is off only the site's admins and managers (and Global Admins)
/// see them. Users always see their own bookings – callers mark those as "yours" regardless of this rule.
/// </summary>
public static class BookedByVisibility
{
    public static bool CanSeeNames(IAccessScope scope, Guid siteId, bool siteShowsBookedBy)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return siteShowsBookedBy || scope.CanManageBookings(siteId);
    }

    /// <summary>
    /// Text for who booked a desk: the user's display name, or "Guest: name (company)" for a guest booking (ADR-048),
    /// followed by " – host X" when <paramref name="includeHost"/> (managers of the site).
    /// </summary>
    public static string Label(string displayName, string? guestName, string? guestCompany, bool includeHost)
    {
        if (guestName is null)
        {
            return displayName;
        }

        var guest = guestCompany is null ? $"Guest: {guestName}" : $"Guest: {guestName} ({guestCompany})";
        return includeHost ? $"{guest} – host {displayName}" : guest;
    }
}
