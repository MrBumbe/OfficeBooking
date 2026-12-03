using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Application.Holidays;

/// <summary>
/// A public holiday or closure day of a site with active upcoming bookings nobody confirmed (T34, ADR-063) – typically
/// bookings made before the day became a holiday.
/// </summary>
/// <param name="SiteId">The site.</param>
/// <param name="SiteName">Its name.</param>
/// <param name="Date">Site-local date.</param>
/// <param name="HolidayName">Name of the holiday or closure day.</param>
/// <param name="Count">Number of unconfirmed bookings that day.</param>
public sealed record HolidayBookingFlag(Guid SiteId, string SiteName, DateOnly Date, string HolidayName, int Count);

/// <summary>
/// Bookings on a site's public holidays and closure days that nobody confirmed (T34, ADR-063): listed for the site's
/// administrators, who cancel or move them in the site bookings list or keep them. No automatic cancellation and no
/// notification of the booker (owner 2026-12-02).
/// </summary>
public interface IHolidayBookingFlags
{
    /// <summary>
    /// Flagged days of the sites the user administers (Site Admin, Global Admin), optionally only of the site
    /// <paramref name="siteId"/> or of the sites following the calendar <paramref name="calendarId"/>; ordered by date
    /// and site.
    /// </summary>
    Task<IReadOnlyList<HolidayBookingFlag>> GetAsync(
        Guid? siteId = null, Guid? calendarId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Keeps a booking on a holiday: marks it confirmed so it is no longer flagged. Allowed for everyone who may cancel
    /// or move it as a manager (<see cref="AccessScopeExtensions.CanManageBookingsOf"/>). Audited.
    /// </summary>
    Task<AdminResult> KeepAsync(Guid bookingId, string? rowVersion, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IHolidayBookingFlags"/>
public sealed partial class HolidayBookingFlags(
    IAppDbContext db,
    IAccessScope scope,
    ISiteHolidays holidays,
    IClock clock,
    ILogger<HolidayBookingFlags> logger) : IHolidayBookingFlags
{
    private const string Module = "Admin";

    public async Task<IReadOnlyList<HolidayBookingFlag>> GetAsync(
        Guid? siteId = null, Guid? calendarId = null, CancellationToken cancellationToken = default)
    {
        var sitesQuery = db.Sites.AsNoTracking().WhereAdministrable(scope, s => s.Id);
        if (siteId is { } onlySite)
        {
            sitesQuery = sitesQuery.Where(s => s.Id == onlySite);
        }

        if (calendarId is { } onlyCalendar)
        {
            sitesQuery = sitesQuery.Where(s => s.HolidayCalendarId == onlyCalendar);
        }

        var sites = await sitesQuery
            .Select(s => new { s.Id, s.Name, s.TimeZoneId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (sites.Count == 0)
        {
            return [];
        }

        // Only as far ahead as unconfirmed bookings go – usually the booking window of a few weeks.
        var now = clock.UtcNow;
        List<Guid> ids = [.. sites.Select(s => s.Id)];
        var candidates = Unconfirmed(now).Where(r => ids.Contains(r.SiteId));
        var lastStart = await candidates
            .OrderByDescending(r => r.StartUtc)
            .Select(r => (DateTimeOffset?)r.StartUtc)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (lastStart is null)
        {
            return [];
        }

        var zones = sites.ToDictionary(s => s.Id, s => TimeZoneInfo.FindSystemTimeZoneById(s.TimeZoneId));
        var todays = zones.ToDictionary(z => z.Key, z => SiteReach.DayOf(now, z.Value));
        var lastDay = DateOnly.FromDateTime(lastStart.Value.UtcDateTime).AddDays(1);
        var found = await holidays.GetForSitesAsync(ids, todays.Values.Min(), lastDay, cancellationToken).ConfigureAwait(false);

        List<SiteDay> days = [.. found.SelectMany(site => site.Value.Keys
            .Where(date => date >= todays[site.Key])
            .Select(date => new SiteDay(site.Key, date, Occupancy.DayUtc(date, zones[site.Key]))))];
        if (days.Count == 0)
        {
            return [];
        }

        var rows = await candidates
            .Where(StartsOnAny(days))
            .Select(r => new { r.SiteId, r.StartUtc })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var names = sites.ToDictionary(s => s.Id, s => s.Name);
        return [.. rows
            .GroupBy(r => (r.SiteId, Date: SiteReach.DayOf(r.StartUtc, zones[r.SiteId])))
            .Select(g => new HolidayBookingFlag(g.Key.SiteId, names[g.Key.SiteId], g.Key.Date, found[g.Key.SiteId][g.Key.Date], g.Count()))
            .OrderBy(f => f.Date)
            .ThenBy(f => f.SiteName, StringComparer.OrdinalIgnoreCase)];
    }

    public async Task<AdminResult> KeepAsync(Guid bookingId, string? rowVersion, CancellationToken cancellationToken = default)
    {
        const string action = "KeepHolidayBooking";
        var row = await (
                from b in db.Bookings
                join d in db.Desks on b.DeskId equals d.Id
                join s in db.Sites on d.SiteId equals s.Id
                where b.Id == bookingId
                select new { Booking = b, SiteId = s.Id, s.TimeZoneId })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, action, row?.SiteId);
        if (row is null)
        {
            return AdminResult.NotFound();
        }

        var booking = row.Booking;
        if (!scope.CanManageBookingsOf(row.SiteId, booking.UserId))
        {
            LogForbidden(action, row.SiteId);
            return AdminResult.Forbidden();
        }

        if (!RowVersions.TrySetOriginal(db.Bookings.Entry(booking), rowVersion))
        {
            return AdminResult.Conflict();
        }

        var now = clock.UtcNow;
        if (!booking.IsActive || booking.EndUtc <= now)
        {
            LogInvalid("Booking.NotChangeable");
            return AdminResult.Invalid(string.Empty, "Only active bookings that have not ended can be kept.");
        }

        var date = SiteReach.DayOf(booking.StartUtc, TimeZoneInfo.FindSystemTimeZoneById(row.TimeZoneId));
        var found = await holidays.GetAsync(row.SiteId, date, date, cancellationToken).ConfigureAwait(false);
        if (!found.ContainsKey(date))
        {
            LogInvalid("Booking.NotOnHoliday");
            return AdminResult.Invalid(string.Empty, "The booking's day is no longer a holiday or closure day.");
        }

        booking.SetHolidayConfirmed(true, now);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AdminResult.Conflict();
        }

        LogKept(booking.Id, date);
        return AdminResult.Ok();
    }

    /// <summary>
    /// Active bookings that have not ended and are not confirmed for a holiday, with their site (the query the flags and
    /// the site bookings list filter on).
    /// </summary>
    private IQueryable<CandidateRow> Unconfirmed(DateTimeOffset now) =>
        from b in db.Bookings.AsNoTracking()
        join d in db.Desks on b.DeskId equals d.Id
        where b.Status == BookingStatus.Active && !b.HolidayConfirmed && b.EndUtc > now
        select new CandidateRow { SiteId = d.SiteId, StartUtc = b.StartUtc };

    /// <summary>Rows that start on one of the site days (balanced OR tree – no deep recursion for many days).</summary>
    private static Expression<Func<CandidateRow, bool>> StartsOnAny(IReadOnlyList<SiteDay> days)
    {
        var row = Expression.Parameter(typeof(CandidateRow), "r");
        var site = Expression.Property(row, nameof(CandidateRow.SiteId));
        var start = Expression.Property(row, nameof(CandidateRow.StartUtc));
        var terms = days.Select(day => (Expression)Expression.AndAlso(
            Expression.Equal(site, Expression.Constant(day.SiteId)),
            Expression.AndAlso(
                Expression.GreaterThanOrEqual(start, Expression.Constant(day.Utc.StartUtc)),
                Expression.LessThan(start, Expression.Constant(day.Utc.EndUtc))))).ToList();
        return Expression.Lambda<Func<CandidateRow, bool>>(HolidayDayFilter.Balanced(terms), row);
    }

    private sealed record SiteDay(Guid SiteId, DateOnly Date, (DateTimeOffset StartUtc, DateTimeOffset EndUtc) Utc);

    /// <summary>Query row (a class with settable members so EF Core can translate filters on it).</summary>
    private sealed class CandidateRow
    {
        public Guid SiteId { get; init; }

        public DateTimeOffset StartUtc { get; init; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Booking {BookingId} on the holiday {Date} kept by an administrator")]
    private partial void LogKept(Guid bookingId, DateOnly date);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin input rejected: {ValidationCode}")]
    private partial void LogInvalid(string validationCode);
}

/// <summary>Builds "starts on one of these days" filters for booking queries (T34).</summary>
public static class HolidayDayFilter
{
    /// <summary>
    /// Bookings (selected by <paramref name="start"/>) that start within one of the UTC <paramref name="days"/>;
    /// no days = nothing.
    /// </summary>
    public static Expression<Func<T, bool>> StartsWithin<T>(
        Expression<Func<T, DateTimeOffset>> start, IEnumerable<(DateTimeOffset StartUtc, DateTimeOffset EndUtc)> days)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(days);
        var body = start.Body;
        var terms = days.Select(day => (Expression)Expression.AndAlso(
            Expression.GreaterThanOrEqual(body, Expression.Constant(day.StartUtc)),
            Expression.LessThan(body, Expression.Constant(day.EndUtc)))).ToList();
        return Expression.Lambda<Func<T, bool>>(Balanced(terms), start.Parameters);
    }

    /// <summary>ORs the terms as a balanced tree (<c>false</c> for none).</summary>
    internal static Expression Balanced(IReadOnlyList<Expression> terms) => terms.Count switch
    {
        0 => Expression.Constant(false),
        1 => terms[0],
        _ => Expression.OrElse(
            Balanced([.. terms.Take(terms.Count / 2)]),
            Balanced([.. terms.Skip(terms.Count / 2)])),
    };
}
