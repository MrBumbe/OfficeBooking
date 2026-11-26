using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Admin.Locations;

/// <summary>
/// Floor plan administration (T17b, ADR-038): upload/replace/remove a floor's plan image and save the layout (desk
/// positions, area rectangles). Same access as the rest of the location hierarchy: Global Admins, and Site Admins / Site
/// Managers of the floor's site – the site is always read from the database.
/// </summary>
public interface IFloorPlanAdminService
{
    Task<AdminResult<FloorPlanEditor>> GetEditorAsync(Guid floorId, CancellationToken cancellationToken = default);

    /// <summary>Creates the floor's plan or replaces its image (the layout is kept). Invalid when the file is not an accepted image.</summary>
    Task<AdminResult> UploadImageAsync(Guid floorId, FloorPlanUpload upload, CancellationToken cancellationToken = default);

    /// <summary>Removes the plan, its image and its layout. Idempotent.</summary>
    Task<AdminResult> DeletePlanAsync(Guid floorId, CancellationToken cancellationToken = default);

    /// <summary>Replaces the plan's layout (see <see cref="FloorPlanLayoutInput"/>); <paramref name="rowVersion"/> is the plan's.</summary>
    Task<AdminResult<FloorPlanLayoutSaved>> SaveLayoutAsync(Guid floorId, FloorPlanLayoutInput input, string? rowVersion, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IFloorPlanAdminService"/>
public sealed partial class FloorPlanAdminService(
    IAppDbContext db,
    IAccessScope scope,
    ILogger<FloorPlanAdminService> logger) : IFloorPlanAdminService
{
    private const string Module = "Admin";

    public async Task<AdminResult<FloorPlanEditor>> GetEditorAsync(Guid floorId, CancellationToken cancellationToken = default)
    {
        var floor = await FloorAsync(floorId, cancellationToken).ConfigureAwait(false);
        var access = Check(floor, "ViewFloorPlan");
        if (!access.Succeeded)
        {
            return AdminResult<FloorPlanEditor>.From(access);
        }

        var plan = await db.FloorPlans.FirstOrDefaultAsync(p => p.FloorId == floorId, cancellationToken).ConfigureAwait(false);
        var planId = plan?.Id;

        var desks = await (
                from d in db.Desks.AsNoTracking()
                join a in db.Areas on d.AreaId equals a.Id
                where a.FloorId == floorId
                orderby a.SortOrder, a.Name, d.Code
                select new
                {
                    d.Id, d.Code, d.Name, d.AreaId, AreaName = a.Name, Active = d.IsActive && a.IsActive, d.IsBookable,
                    Position = db.FloorPlanDesks.Where(p => p.DeskId == d.Id && p.FloorPlanId == planId)
                        .Select(p => new { p.X, p.Y, p.Width, p.Height, p.Rotation }).FirstOrDefault(),
                })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var areas = await db.Areas.AsNoTracking()
            .Where(a => a.FloorId == floorId)
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Name)
            .Select(a => new
            {
                a.Id, a.Name, a.IsActive,
                Shape = db.FloorPlanAreas.Where(s => s.AreaId == a.Id && s.FloorPlanId == planId)
                    .Select(s => new { s.X, s.Y, s.Width, s.Height }).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var info = plan is null ? null : ToInfo(plan);
        return AdminResult<FloorPlanEditor>.Ok(new FloorPlanEditor(
            floorId,
            floor!.Path,
            floor.Name,
            floor.IsActive,
            info,
            [.. desks.Select(d => new PlanDeskItem(
                d.Id, d.Code, d.Name, d.AreaId, d.AreaName, d.Active, d.IsBookable,
                d.Position is null || info is null ? null
                    : new PlanDeskPlacement(d.Position.X, d.Position.Y, d.Position.Width, d.Position.Height, d.Position.Rotation)))],
            [.. areas.Select(a => new PlanAreaItem(
                a.Id, a.Name, a.IsActive,
                a.Shape is null || info is null ? null : new PlanRect(a.Shape.X, a.Shape.Y, a.Shape.Width, a.Shape.Height)))],
            floor.DeskFill));
    }

    public async Task<AdminResult> UploadImageAsync(Guid floorId, FloorPlanUpload upload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var floor = await FloorAsync(floorId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "UploadFloorPlan", floor?.Path.SiteId);
        var access = Check(floor, "UploadFloorPlan");
        if (!access.Succeeded)
        {
            return access;
        }

        if (!FloorPlanImageInspector.TryInspect(upload.Data, upload.FileName, out var image, out var error))
        {
            LogImageRejected(floorId, upload.Data.Length, error);
            return AdminResult.Invalid(nameof(FloorPlanUpload.Data), error);
        }

        var plan = await db.FloorPlans.FirstOrDefaultAsync(p => p.FloorId == floorId, cancellationToken).ConfigureAwait(false);
        var replaced = plan is not null;
        if (plan is null)
        {
            plan = FloorPlan.Create(floorId, image!);
            db.FloorPlans.Add(plan);
            db.FloorPlanImages.Add(FloorPlanImage.Create(plan.Id, upload.Data));
        }
        else
        {
            plan.ReplaceImage(image!);
            var stored = await db.FloorPlanImages.FirstOrDefaultAsync(i => i.FloorPlanId == plan.Id, cancellationToken).ConfigureAwait(false);
            if (stored is null)
            {
                db.FloorPlanImages.Add(FloorPlanImage.Create(plan.Id, upload.Data));
            }
            else
            {
                stored.Replace(upload.Data);
            }
        }

        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogImageStored(plan.Id, floorId, image!.ContentType, image.Width, image.Height, image.SizeBytes, replaced);
        }

        return saved;
    }

    public async Task<AdminResult> DeletePlanAsync(Guid floorId, CancellationToken cancellationToken = default)
    {
        var floor = await FloorAsync(floorId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "DeleteFloorPlan", floor?.Path.SiteId);
        var access = Check(floor, "DeleteFloorPlan");
        if (!access.Succeeded)
        {
            return access;
        }

        var plan = await db.FloorPlans.FirstOrDefaultAsync(p => p.FloorId == floorId, cancellationToken).ConfigureAwait(false);
        if (plan is null)
        {
            return AdminResult.Ok();
        }

        await FloorPlanRemoval.RemoveAsync(db, plan, cancellationToken).ConfigureAwait(false);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogPlanDeleted(plan.Id, floorId);
        }

        return saved;
    }

    public async Task<AdminResult<FloorPlanLayoutSaved>> SaveLayoutAsync(
        Guid floorId,
        FloorPlanLayoutInput input,
        string? rowVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var floor = await FloorAsync(floorId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "SaveFloorPlanLayout", floor?.Path.SiteId);
        var access = Check(floor, "SaveFloorPlanLayout");
        if (!access.Succeeded)
        {
            return AdminResult<FloorPlanLayoutSaved>.From(access);
        }

        var plan = await db.FloorPlans.FirstOrDefaultAsync(p => p.FloorId == floorId, cancellationToken).ConfigureAwait(false);
        if (plan is null)
        {
            return Rejected("NoPlan", "Upload a floor plan image first.");
        }

        if (!RowVersions.TrySetOriginal(db.FloorPlans.Entry(plan), rowVersion))
        {
            return Conflict(plan.Id);
        }

        if (input.Desks.Count > FloorPlanLayoutInput.MaxItems || input.Areas.Count > FloorPlanLayoutInput.MaxItems)
        {
            return Rejected("TooMany", "The layout has too many items.");
        }

        var deskIds = input.Desks.Select(d => d.DeskId).ToList();
        var areaIds = input.Areas.Select(a => a.AreaId).ToList();
        if (deskIds.Distinct().Count() != deskIds.Count || areaIds.Distinct().Count() != areaIds.Count)
        {
            return Rejected("Duplicate", "A desk or area appears more than once in the layout.");
        }

        // Only desks and areas of this floor (read from the database) may be placed on its plan.
        var floorDeskIds = await (
                from d in db.Desks
                join a in db.Areas on d.AreaId equals a.Id
                where a.FloorId == floorId && deskIds.Contains(d.Id)
                select d.Id)
            .CountAsync(cancellationToken)
            .ConfigureAwait(false);
        var floorAreaIds = await db.Areas.CountAsync(a => a.FloorId == floorId && areaIds.Contains(a.Id), cancellationToken).ConfigureAwait(false);
        if (floorDeskIds != deskIds.Count || floorAreaIds != areaIds.Count)
        {
            return Rejected("OtherFloor", "The layout contains desks or areas that are not on this floor. Reload the page and try again.");
        }

        var placements = await db.FloorPlanDesks
            .Where(p => p.FloorPlanId == plan.Id || deskIds.Contains(p.DeskId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var shapes = await db.FloorPlanAreas.Where(s => s.FloorPlanId == plan.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ApplyDesks(plan.Id, input.Desks, placements);
            ApplyAreas(plan.Id, input.Areas, shapes);
        }
        catch (DomainValidationException ex)
        {
            return Rejected(ex.Code, ex.Message);
        }

        plan.MarkLayoutChanged();
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Outcome == AdminOutcome.Conflict)
        {
            return Conflict(plan.Id);
        }

        if (!saved.Succeeded)
        {
            return AdminResult<FloorPlanLayoutSaved>.From(saved);
        }

        LogLayoutSaved(plan.Id, input.Desks.Count, input.Areas.Count);
        return AdminResult<FloorPlanLayoutSaved>.Ok(new FloorPlanLayoutSaved(input.Desks.Count, input.Areas.Count));
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private void ApplyDesks(Guid planId, IReadOnlyList<DeskPlacementInput> desks, List<FloorPlanDesk> existing)
    {
        var byDesk = existing.ToDictionary(p => p.DeskId);
        foreach (var desk in desks)
        {
            if (byDesk.Remove(desk.DeskId, out var placement) && placement.FloorPlanId == planId)
            {
                placement.MoveTo(desk.X, desk.Y);
                placement.SetShape(desk.Width, desk.Height, desk.Rotation);
            }
            else
            {
                if (placement is not null)
                {
                    db.FloorPlanDesks.Remove(placement); // still on another plan (desk moved floors meanwhile)
                }

                var created = FloorPlanDesk.Create(planId, desk.DeskId, desk.X, desk.Y);
                created.SetShape(desk.Width, desk.Height, desk.Rotation);
                db.FloorPlanDesks.Add(created);
            }
        }

        // Desks of this plan that the layout no longer lists come off the plan.
        db.FloorPlanDesks.RemoveRange(byDesk.Values.Where(p => p.FloorPlanId == planId));
    }

    private void ApplyAreas(Guid planId, IReadOnlyList<AreaShapeInput> areas, List<FloorPlanArea> existing)
    {
        var byArea = existing.ToDictionary(s => s.AreaId);
        foreach (var area in areas)
        {
            if (byArea.Remove(area.AreaId, out var shape))
            {
                shape.Set(area.X, area.Y, area.Width, area.Height);
            }
            else
            {
                db.FloorPlanAreas.Add(FloorPlanArea.Create(planId, area.AreaId, area.X, area.Y, area.Width, area.Height));
            }
        }

        db.FloorPlanAreas.RemoveRange(byArea.Values);
    }

    private FloorPlanInfo ToInfo(FloorPlan plan) => new(
        plan.Id, plan.ImageContentType, plan.ImageWidth, plan.ImageHeight, plan.ImageSizeBytes, plan.ImageSha256, plan.FileName,
        plan.ModifiedAt ?? plan.CreatedAt, RowVersions.Get(db.FloorPlans.Entry(plan)));

    private Task<FloorRow?> FloorAsync(Guid floorId, CancellationToken cancellationToken) =>
        (from f in db.Floors.AsNoTracking()
         where f.Id == floorId
         join b in db.Buildings on f.BuildingId equals b.Id
         join s in db.Sites on b.SiteId equals s.Id
         select new FloorRow(
             f.Name,
             f.IsActive,
             s.PlanDeskFill,
             new LocationPath(
                 s.Id, s.Name, b.Id, b.Name, f.Id, f.Name, null, null,
                 !s.IsActive ? s.Name : !b.IsActive ? b.Name : !f.IsActive ? f.Name : null))).FirstOrDefaultAsync(cancellationToken);

    private AdminResult Check(FloorRow? floor, string action)
    {
        if (floor is null)
        {
            return AdminResult.NotFound();
        }

        if (!scope.CanManageSite(floor.Path.SiteId))
        {
            LogForbidden(action, floor.Path.SiteId);
            return AdminResult.Forbidden();
        }

        return AdminResult.Ok();
    }

    private async Task<AdminResult> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AdminResult.Ok();
        }
        catch (DbUpdateConcurrencyException)
        {
            return AdminResult.Conflict();
        }
        catch (Exception ex) when (ex is UniqueConstraintViolationException or ReferenceConstraintViolationException)
        {
            // A plan was created, or a desk/area removed, by someone else meanwhile.
            LogConcurrentChange(ex.GetType().Name);
            return AdminResult.Conflict();
        }
    }

    private AdminResult<FloorPlanLayoutSaved> Rejected(string code, string message)
    {
        LogLayoutRejected(code);
        return AdminResult<FloorPlanLayoutSaved>.From(AdminResult.Invalid(string.Empty, message));
    }

    private AdminResult<FloorPlanLayoutSaved> Conflict(Guid planId)
    {
        LogConflict(planId);
        return AdminResult<FloorPlanLayoutSaved>.From(AdminResult.Conflict());
    }

    private sealed record FloorRow(string Name, bool IsActive, PlanDeskFill DeskFill, LocationPath Path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Floor plan {FloorPlanId} image stored for floor {FloorId}: {ContentType} {Width}x{Height}, {SizeBytes} bytes (replaced: {Replaced})")]
    private partial void LogImageStored(Guid floorPlanId, Guid floorId, string contentType, int width, int height, int sizeBytes, bool replaced);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Floor plan upload for floor {FloorId} rejected ({SizeBytes} bytes): {Reason}")]
    private partial void LogImageRejected(Guid floorId, int sizeBytes, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Floor plan {FloorPlanId} of floor {FloorId} deleted")]
    private partial void LogPlanDeleted(Guid floorPlanId, Guid floorId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Floor plan {FloorPlanId} layout saved: {DeskCount} desks, {AreaCount} areas")]
    private partial void LogLayoutSaved(Guid floorPlanId, int deskCount, int areaCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Floor plan layout rejected: {ValidationCode}")]
    private partial void LogLayoutRejected(string validationCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Floor plan {FloorPlanId} layout save rejected: changed by someone else (stale row version)")]
    private partial void LogConflict(Guid floorPlanId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Floor plan change rejected: concurrent change ({ExceptionType})")]
    private partial void LogConcurrentChange(string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid targetSiteId);
}

/// <summary>Removes a plan with its layout as tracked changes (placements are audited); the image goes with the plan.</summary>
internal static class FloorPlanRemoval
{
    public static async Task RemoveAsync(IAppDbContext db, FloorPlan plan, CancellationToken cancellationToken)
    {
        db.FloorPlanDesks.RemoveRange(
            await db.FloorPlanDesks.Where(p => p.FloorPlanId == plan.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
        db.FloorPlanAreas.RemoveRange(
            await db.FloorPlanAreas.Where(s => s.FloorPlanId == plan.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
        db.FloorPlans.Remove(plan);
    }
}
