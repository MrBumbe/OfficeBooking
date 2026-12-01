using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Bookings;

/// <summary>
/// Read side of floor plans (T17b, ADR-038) for the booking, reschedule and occupancy views and the image endpoint.
/// A plan is visible to every signed-in user while its floor, building and site are active (like the booking grid), and
/// always to those who manage the site (the editor shows plans of inactive floors too).
/// </summary>
public interface IFloorPlanQueries
{
    /// <summary>The plan and its layout, or <c>null</c> when the floor has none or it is not visible to the user.</summary>
    Task<FloorPlanLayout?> GetLayoutAsync(Guid floorId, CancellationToken cancellationToken = default);

    /// <summary>The image of plan <paramref name="floorPlanId"/>, or <c>null</c> when it does not exist or is not visible.</summary>
    Task<FloorPlanImageContent?> GetImageAsync(Guid floorPlanId, CancellationToken cancellationToken = default);
}

/// <summary>
/// A floor plan with desk placements (by desk id) and area rectangles. <see cref="ShowDeskLabels"/> is the site's setting
/// for desk codes as text on the markers (T17e), <see cref="DeskFill"/> how desk shapes are filled (T17g).
/// </summary>
public sealed record FloorPlanLayout(
    Guid FloorPlanId,
    Guid FloorId,
    int Width,
    int Height,
    string ImageVersion,
    IReadOnlyDictionary<Guid, PlanDeskPlacement> Desks,
    IReadOnlyDictionary<Guid, PlanRect> Areas,
    bool ShowDeskLabels = false,
    PlanDeskFill DeskFill = PlanDeskFill.Translucent);

public sealed record FloorPlanImageContent(byte[] Data, string ContentType, string Sha256);

/// <inheritdoc cref="IFloorPlanQueries"/>
public sealed class FloorPlanQueries(IAppDbContext db, IAccessScope scope, IClock clock) : IFloorPlanQueries
{
    public async Task<FloorPlanLayout?> GetLayoutAsync(Guid floorId, CancellationToken cancellationToken = default)
    {
        var plan = await PlansWithFloor(db.FloorPlans.Where(p => p.FloorId == floorId))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (plan is null || !IsVisible(plan))
        {
            return null;
        }

        var desks = await db.FloorPlanDesks.AsNoTracking()
            .Where(p => p.FloorPlanId == plan.Id)
            .Select(p => new { p.DeskId, p.X, p.Y, p.Width, p.Height, p.Rotation })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var areas = await db.FloorPlanAreas.AsNoTracking()
            .Where(s => s.FloorPlanId == plan.Id)
            .Select(s => new { s.AreaId, s.X, s.Y, s.Width, s.Height })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new FloorPlanLayout(
            plan.Id,
            plan.FloorId,
            plan.Width,
            plan.Height,
            plan.Sha256[..16],
            desks.ToDictionary(d => d.DeskId, d => new PlanDeskPlacement(d.X, d.Y, d.Width, d.Height, d.Rotation)),
            areas.ToDictionary(a => a.AreaId, a => new PlanRect(a.X, a.Y, a.Width, a.Height)),
            plan.ShowDeskLabels,
            plan.DeskFill);
    }

    public async Task<FloorPlanImageContent?> GetImageAsync(Guid floorPlanId, CancellationToken cancellationToken = default)
    {
        var plan = await PlansWithFloor(db.FloorPlans.Where(p => p.Id == floorPlanId))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (plan is null || !IsVisible(plan))
        {
            return null;
        }

        var data = await db.FloorPlanImages.AsNoTracking()
            .Where(i => i.FloorPlanId == floorPlanId)
            .Select(i => i.Data)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return data is null ? null : new FloorPlanImageContent(data, plan.ContentType, plan.Sha256);
    }

    /// <summary>Managers of the site always (editor); others when the plan is active and they reach the site (T17k).</summary>
    private bool IsVisible(PlanRow plan) =>
        scope.CanManageBookings(plan.SiteId) || (plan.Active && SiteReach.CanReach(scope, plan.SiteId, plan.TimeZoneId, clock.UtcNow));

    /// <summary>Filter <paramref name="plans"/> before this projection (a constructor projection cannot be filtered in SQL).</summary>
    private IQueryable<PlanRow> PlansWithFloor(IQueryable<Domain.Locations.FloorPlan> plans) =>
        from p in plans.AsNoTracking()
        join f in db.Floors on p.FloorId equals f.Id
        join b in db.Buildings on f.BuildingId equals b.Id
        join s in db.Sites on b.SiteId equals s.Id
        select new PlanRow(p.Id, p.FloorId, s.Id, s.TimeZoneId, f.IsActive && b.IsActive && s.IsActive, p.ImageWidth, p.ImageHeight, p.ImageSha256, p.ImageContentType, s.ShowDeskLabelsOnPlan, s.PlanDeskFill);

    private sealed record PlanRow(Guid Id, Guid FloorId, Guid SiteId, string TimeZoneId, bool Active, int Width, int Height, string Sha256, string ContentType, bool ShowDeskLabels, PlanDeskFill DeskFill);
}
