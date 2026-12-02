using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;

namespace OfficeBooking.Application.Holidays;

/// <summary>
/// Which years are missing from the holiday calendars in use (T33 reminder): the current year always, and from
/// <see cref="ReminderMonth"/> on also next year. A calendar is "in use" when an active site links to it; a year is
/// missing when the calendar has no entry in it.
/// </summary>
public static class HolidayCoverage
{
    /// <summary>From 1 October, next year's holidays are expected.</summary>
    public const int ReminderMonth = 10;

    /// <summary>The years that should be covered on <paramref name="today"/>.</summary>
    public static IReadOnlyList<int> YearsToCheck(DateOnly today) =>
        today.Month >= ReminderMonth ? [today.Year, today.Year + 1] : [today.Year];

    /// <summary>Calendars in use with a missing year, ordered by year and calendar name.</summary>
    public static async Task<IReadOnlyList<MissingHolidayYear>> FindMissingAsync(
        IAppDbContext db, DateOnly today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var years = YearsToCheck(today);
        var used = await (
                from s in db.Sites.AsNoTracking()
                join c in db.HolidayCalendars on s.HolidayCalendarId equals c.Id
                where s.IsActive
                select new { CalendarId = c.Id, CalendarName = c.Name, SiteName = s.Name })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (used.Count == 0)
        {
            return [];
        }

        var calendarIds = used.Select(u => u.CalendarId).Distinct().ToList();
        var first = new DateOnly(years.Min(), 1, 1);
        var last = new DateOnly(years.Max(), 12, 31);
        var covered = (await db.Holidays.AsNoTracking()
                .Where(h => calendarIds.Contains(h.CalendarId) && h.Date >= first && h.Date <= last)
                .Select(h => new { h.CalendarId, h.Date.Year })
                .Distinct()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .Select(h => (h.CalendarId, h.Year))
            .ToHashSet();

        return [.. used
            .GroupBy(u => (u.CalendarId, u.CalendarName))
            .SelectMany(g => years
                .Where(year => !covered.Contains((g.Key.CalendarId, year)))
                .Select(year => new MissingHolidayYear(
                    g.Key.CalendarId, g.Key.CalendarName, year,
                    [.. g.Select(u => u.SiteName).Order(StringComparer.CurrentCultureIgnoreCase)])))
            .OrderBy(m => m.Year)
            .ThenBy(m => m.CalendarName, StringComparer.CurrentCultureIgnoreCase)];
    }
}
