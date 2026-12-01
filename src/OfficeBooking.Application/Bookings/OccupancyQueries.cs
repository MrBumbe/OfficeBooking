using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Bookings;

/// <summary>
/// Occupancy by date (T17): how busy a site and its floors are on one site-local day, and who sits where on a floor.
/// Open to every signed-in user; names follow <see cref="BookedByVisibility"/>. Only active locations and active desks of
/// resource type Desk in active areas are counted; cancelled bookings are ignored, ended ones are not (history).
/// </summary>
public interface IOccupancyQueries
{
    /// <summary>
    /// Floors of <paramref name="siteId"/> with capacity and occupied desks on <paramref name="date"/> (site-local; today
    /// when <c>null</c> or implausibly far away), or <c>null</c> when the site does not exist or is inactive.
    /// </summary>
    Task<SiteOccupancy?> GetSiteOccupancyAsync(Guid siteId, DateOnly? date, CancellationToken cancellationToken = default);

    /// <summary>
    /// Desks of <paramref name="floorId"/> per area with their bookings on <paramref name="date"/>, or <c>null</c> when the
    /// floor does not exist or it or a location above it is inactive.
    /// </summary>
    Task<FloorOccupancy?> GetFloorOccupancyAsync(Guid floorId, DateOnly? date, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IOccupancyQueries"/>
public sealed class OccupancyQueries(IAppDbContext db, ICurrentActor actor, IAccessScope scope, IClock clock) : IOccupancyQueries
{
    /// <summary>Dates further than this from today fall back to today (guards against absurd query values).</summary>
    public const int MaxYearsFromToday = 5;

    public async Task<SiteOccupancy?> GetSiteOccupancyAsync(Guid siteId, DateOnly? date, CancellationToken cancellationToken = default)
    {
        var site = await db.Sites.AsNoTracking()
            .Where(s => s.Id == siteId && s.IsActive)
            .Select(s => new { s.Id, s.Name, s.TimeZoneId })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (site is null || !SiteReach.CanReach(scope, site.Id, site.TimeZoneId, clock.UtcNow))
        {
            return null; // hidden unless the user reaches the site (T17k)
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(site.TimeZoneId);
        var today = Today(zone);
        var day = Resolve(date, today);
        var (startUtc, endUtc) = Occupancy.DayUtc(day, zone);

        var desks = CountedDesks().Where(x => x.Desk.SiteId == siteId);

        var floors = await desks
            .GroupBy(x => new
            {
                BuildingId = x.Building.Id,
                BuildingName = x.Building.Name,
                BuildingSort = x.Building.SortOrder,
                FloorId = x.Floor.Id,
                FloorName = x.Floor.Name,
                FloorSort = x.Floor.SortOrder,
            })
            .Select(g => new { g.Key, Bookable = g.Count(x => x.Desk.IsBookable) })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var occupied = await (
                from x in desks
                where db.Bookings.Any(b => b.DeskId == x.Desk.Id && b.Status != BookingStatus.Cancelled
                                           && b.StartUtc < endUtc && startUtc < b.EndUtc)
                group x by x.Floor.Id into g
                select new { FloorId = g.Key, Occupied = g.Count(), NotBookable = g.Count(x => !x.Desk.IsBookable) })
            .ToDictionaryAsync(r => r.FloorId, cancellationToken)
            .ConfigureAwait(false);

        var summaries = floors
            .OrderBy(f => f.Key.BuildingSort).ThenBy(f => f.Key.BuildingName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Key.FloorSort).ThenBy(f => f.Key.FloorName, StringComparer.OrdinalIgnoreCase)
            .Select(f =>
            {
                var o = occupied.GetValueOrDefault(f.Key.FloorId);
                return new FloorOccupancySummary(
                    f.Key.BuildingId, f.Key.BuildingName, f.Key.FloorId, f.Key.FloorName,
                    f.Bookable + (o?.NotBookable ?? 0), o?.Occupied ?? 0);
            })
            .ToList();

        return new SiteOccupancy(site.Id, site.Name, site.TimeZoneId, day, today, summaries);
    }

    public async Task<FloorOccupancy?> GetFloorOccupancyAsync(Guid floorId, DateOnly? date, CancellationToken cancellationToken = default)
    {
        var floor = await (
                from f in db.Floors.AsNoTracking()
                join b in db.Buildings on f.BuildingId equals b.Id
                join s in db.Sites on b.SiteId equals s.Id
                where f.Id == floorId && f.IsActive && b.IsActive && s.IsActive
                select new
                {
                    SiteId = s.Id,
                    SiteName = s.Name,
                    s.TimeZoneId,
                    s.ShowBookedBy,
                    BuildingId = b.Id,
                    BuildingName = b.Name,
                    FloorName = f.Name,
                })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (floor is null || !SiteReach.CanReach(scope, floor.SiteId, floor.TimeZoneId, clock.UtcNow))
        {
            return null;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(floor.TimeZoneId);
        var day = Resolve(date, Today(zone));
        var (startUtc, endUtc) = Occupancy.DayUtc(day, zone);
        var showNames = BookedByVisibility.CanSeeNames(scope, floor.SiteId, floor.ShowBookedBy);
        var userId = actor.UserId;

        var desks = await CountedDesks()
            .Where(x => x.Floor.Id == floorId)
            .OrderBy(x => x.Area.SortOrder).ThenBy(x => x.Area.Name).ThenBy(x => x.Desk.Code)
            .Select(x => new { AreaId = x.Area.Id, AreaName = x.Area.Name, x.Desk.Id, x.Desk.Code, x.Desk.Name, x.Desk.IsBookable })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var bookings = await (
                from b in db.Bookings.AsNoTracking()
                join d in db.Desks on b.DeskId equals d.Id
                join a in db.Areas on d.AreaId equals a.Id
                join u in db.Users on b.UserId equals u.Id
                where a.FloorId == floorId && b.Status != BookingStatus.Cancelled && b.StartUtc < endUtc && startUtc < b.EndUtc
                orderby b.StartUtc, b.EndUtc
                select new { b.Id, b.DeskId, b.UserId, b.StartUtc, b.EndUtc, u.DisplayName, b.GuestName, b.GuestCompany })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var byDesk = bookings
            .GroupBy(b => b.DeskId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<OccupancyBooking>)[.. g.Select(b => new OccupancyBooking(
                    b.Id,
                    TimeZoneInfo.ConvertTime(b.StartUtc, zone).DateTime,
                    TimeZoneInfo.ConvertTime(b.EndUtc, zone).DateTime,
                    b.UserId == userId && b.GuestName == null,
                    BookedByVisibility.CanSeeName(scope, floor.SiteId, floor.ShowBookedBy, b.UserId) || (b.GuestName != null && b.UserId == userId)
                        ? BookedByVisibility.Label(b.DisplayName, b.GuestName, b.GuestCompany, BookedByVisibility.ShowsHost(scope, floor.SiteId, b.UserId))
                        : null))]);

        var areas = desks
            .GroupBy(d => (d.AreaId, d.AreaName))
            .Select(g => new AreaOccupancy(g.Key.AreaId, g.Key.AreaName,
                [.. g.Select(d => new DeskOccupancy(d.Id, d.Code, d.Name, d.IsBookable, byDesk.GetValueOrDefault(d.Id) ?? []))]))
            .ToList();

        return new FloorOccupancy(floor.SiteId, floor.SiteName, floor.TimeZoneId, floor.BuildingId, floor.BuildingName,
            floorId, floor.FloorName, day, showNames, areas);
    }

    /// <summary><paramref name="date"/>, or <paramref name="today"/> when missing or more than <see cref="MaxYearsFromToday"/> years away.</summary>
    public static DateOnly Resolve(DateOnly? date, DateOnly today) =>
        date is { } d && d >= today.AddYears(-MaxYearsFromToday) && d <= today.AddYears(MaxYearsFromToday) ? d : today;

    private DateOnly Today(TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, zone).DateTime);

    /// <summary>Active desks (resource type Desk) in active areas, floors and buildings – the ones occupancy counts.</summary>
    private IQueryable<CountedDesk> CountedDesks() =>
        from d in db.Desks.AsNoTracking()
        join a in db.Areas on d.AreaId equals a.Id
        join f in db.Floors on a.FloorId equals f.Id
        join b in db.Buildings on f.BuildingId equals b.Id
        where d.IsActive && d.ResourceType == ResourceType.Desk && a.IsActive && f.IsActive && b.IsActive
        select new CountedDesk { Desk = d, Area = a, Floor = f, Building = b };

    /// <summary>Member-init projection (not a constructor) so EF Core can translate member access on it.</summary>
    private sealed class CountedDesk
    {
        public required Desk Desk { get; init; }

        public required Area Area { get; init; }

        public required Floor Floor { get; init; }

        public required Building Building { get; init; }
    }
}
