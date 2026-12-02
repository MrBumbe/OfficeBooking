using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;

namespace OfficeBooking.Application.Holidays;

/// <summary>
/// The holidays of a site (T33, ADR-063): the entries of the site's calendar that the site has not switched off, plus the
/// site's own closure days (whose name wins on the same date). A holiday warns, it never blocks – booking it needs a
/// confirmation, dashboard and attendance count it as a closed day.
/// </summary>
public interface ISiteHolidays
{
    /// <summary>Holiday names by site-local date for <paramref name="from"/>–<paramref name="to"/> (inclusive).</summary>
    Task<IReadOnlyDictionary<DateOnly, string>> GetAsync(Guid siteId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>Same as <see cref="GetAsync"/> for several sites in one go (dashboard, attendance).</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyDictionary<DateOnly, string>>> GetForSitesAsync(
        IReadOnlyCollection<Guid> siteIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISiteHolidays"/>
public sealed class SiteHolidays(IAppDbContext db) : ISiteHolidays
{
    private static readonly IReadOnlyDictionary<DateOnly, string> None = new Dictionary<DateOnly, string>();

    public async Task<IReadOnlyDictionary<DateOnly, string>> GetAsync(
        Guid siteId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default) =>
        (await GetForSitesAsync([siteId], from, to, cancellationToken).ConfigureAwait(false)).GetValueOrDefault(siteId) ?? None;

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyDictionary<DateOnly, string>>> GetForSitesAsync(
        IReadOnlyCollection<Guid> siteIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(siteIds);
        var result = new Dictionary<Guid, IReadOnlyDictionary<DateOnly, string>>();
        if (siteIds.Count == 0 || to < from)
        {
            return result;
        }

        var ids = siteIds.Distinct().ToList();
        var calendars = await db.Sites.AsNoTracking()
            .Where(s => ids.Contains(s.Id) && s.HolidayCalendarId != null)
            .Select(s => new { s.Id, CalendarId = s.HolidayCalendarId!.Value })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var calendarIds = calendars.Select(c => c.CalendarId).Distinct().ToList();

        var holidays = calendarIds.Count == 0
            ? []
            : await db.Holidays.AsNoTracking()
                .Where(h => calendarIds.Contains(h.CalendarId) && h.Date >= from && h.Date <= to)
                .Select(h => new { h.CalendarId, h.Date, h.Name })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        var optOuts = calendarIds.Count == 0
            ? []
            : await db.SiteHolidayOptOuts.AsNoTracking()
                .Where(o => ids.Contains(o.SiteId) && o.Date >= from && o.Date <= to)
                .Select(o => new { o.SiteId, o.Date })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        var closures = await db.SiteClosureDays.AsNoTracking()
            .Where(c => ids.Contains(c.SiteId) && c.Date >= from && c.Date <= to)
            .Select(c => new { c.SiteId, c.Date, c.Name })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var calendarOf = calendars.ToDictionary(c => c.Id, c => c.CalendarId);
        var byCalendar = holidays.ToLookup(h => h.CalendarId);
        var optOutSet = optOuts.Select(o => (o.SiteId, o.Date)).ToHashSet();
        var closuresBySite = closures.ToLookup(c => c.SiteId);
        foreach (var siteId in ids)
        {
            var days = new Dictionary<DateOnly, string>();
            if (calendarOf.TryGetValue(siteId, out var calendarId))
            {
                foreach (var holiday in byCalendar[calendarId].Where(h => !optOutSet.Contains((siteId, h.Date))))
                {
                    days[holiday.Date] = holiday.Name;
                }
            }

            foreach (var closure in closuresBySite[siteId])
            {
                days[closure.Date] = closure.Name;
            }

            if (days.Count > 0)
            {
                result[siteId] = days;
            }
        }

        return result;
    }
}
