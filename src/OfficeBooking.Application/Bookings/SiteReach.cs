using System.Globalization;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Bookings;

/// <summary>
/// Site access for booking (T17k, ADR-046) in the site's own time zone: whether the user reaches a site today, and
/// whether a booking day lies within the user's access (a grant with a last day).
/// </summary>
public static class SiteReach
{
    /// <summary>Today in the site's time zone.</summary>
    public static DateOnly Today(string timeZoneId, DateTimeOffset now) =>
        DayOf(now, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));

    /// <summary>The site-local date of an instant.</summary>
    public static DateOnly DayOf(DateTimeOffset instant, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);

    /// <summary>Whether the user may see (and book on) the site now.</summary>
    public static bool CanReach(IAccessScope scope, Guid siteId, string timeZoneId, DateTimeOffset now) =>
        scope.CanBookOnSite(siteId, Today(timeZoneId, now));

    /// <summary>A violation when <paramref name="day"/> lies after the user's last day of access to the site.</summary>
    public static PolicyViolation? AccessEndedViolation(IAccessScope scope, Guid siteId, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.CanBookOnSite(siteId, day))
        {
            return null;
        }

        var lastDay = scope.BookingSites.TryGetValue(siteId, out var last) && last is { } value
            ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
        return new PolicyViolation(
            PolicyViolationCode.AccessEnded,
            lastDay is null
                ? "You do not have access to book on this site."
                : $"Your access to this site ends on {lastDay}. You cannot book after that day.");
    }
}
