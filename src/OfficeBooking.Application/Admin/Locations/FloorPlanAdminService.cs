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
    IClock clock,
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
                    DeskActive = d.IsActive, Booked = db.Bookings.Any(b => b.DeskId == d.Id),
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

        var siteId = floor!.Path.SiteId;
        var siteCodes = await db.Desks.AsNoTracking()
            .Where(d => d.SiteId == siteId)
            .OrderBy(d => d.Code)
            .Select(d => d.Code)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var info = plan is null ? null : ToInfo(plan);
        return AdminResult<FloorPlanEditor>.Ok(new FloorPlanEditor(
            floorId,
            floor.Path,
            floor.Name,
            floor.IsActive,
            info,
            [.. desks.Select(d => new PlanDeskItem(
                d.Id, d.Code, d.Name, d.AreaId, d.AreaName, d.Active, d.IsBookable,
                d.Position is null || info is null ? null
                    : new PlanDeskPlacement(d.Position.X, d.Position.Y, d.Position.Width, d.Position.Height, d.Position.Rotation),
                d.Booked, d.DeskActive))],
            [.. areas.Select(a => new PlanAreaItem(
                a.Id, a.Name, a.IsActive,
                a.Shape is null || info is null ? null : new PlanRect(a.Shape.X, a.Shape.Y, a.Shape.Width, a.Shape.Height)))],
            floor.DeskFill)
        {
            SiteDeskCodes = siteCodes,
        });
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

        if (input.Desks.Count > FloorPlanLayoutInput.MaxItems || input.Areas.Count > FloorPlanLayoutInput.MaxItems
            || input.NewDesks.Count > FloorPlanLayoutInput.MaxNewDesks
            || input.DeleteDeskIds.Count > FloorPlanLayoutInput.MaxItems || input.DeactivateDeskIds.Count > FloorPlanLayoutInput.MaxItems
            || input.NewAreas.Count > FloorPlanLayoutInput.MaxAreaChanges || input.RenameAreas.Count > FloorPlanLayoutInput.MaxAreaChanges)
        {
            return Rejected("TooMany", "The layout has too many items.");
        }

        // New areas first (T17i): the layout refers to them by their temporary keys, which become their real ids.
        var areaChanges = await PrepareAreaChangesAsync(floorId, input, cancellationToken).ConfigureAwait(false);
        if (areaChanges.Error is { } areaError)
        {
            return areaError;
        }

        input = areaChanges.Remap(input);
        var deskIds = input.Desks.Select(d => d.DeskId).ToList();
        var areaIds = input.Areas.Select(a => a.AreaId).Where(id => !areaChanges.CreatedIds.Contains(id)).ToList();
        var shapeIds = input.Areas.Select(a => a.AreaId).ToList();
        var deleteIds = input.DeleteDeskIds.ToHashSet();
        var deactivateIds = input.DeactivateDeskIds.ToHashSet();
        if (deskIds.Distinct().Count() != deskIds.Count || shapeIds.Distinct().Count() != shapeIds.Count
            || deleteIds.Count != input.DeleteDeskIds.Count || deactivateIds.Count != input.DeactivateDeskIds.Count)
        {
            return Rejected("Duplicate", "A desk or area appears more than once in the layout.");
        }

        if (deskIds.Any(deleteIds.Contains) || deactivateIds.Overlaps(deleteIds))
        {
            return Rejected("DeletedDeskInLayout", "A desk that is deleted cannot stay on the plan. Reload the page and try again.");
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

        var deskChanges = await PrepareDeskChangesAsync(
            floorId, floor!.Path.SiteId, input, deleteIds, deactivateIds, areaChanges.CreatedIds, cancellationToken).ConfigureAwait(false);
        if (deskChanges.Error is { } changeError)
        {
            return changeError;
        }

        var placements = await db.FloorPlanDesks
            .Where(p => p.FloorPlanId == plan.Id || deskIds.Contains(p.DeskId) || deleteIds.Contains(p.DeskId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var shapes = await db.FloorPlanAreas.Where(s => s.FloorPlanId == plan.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

        areaChanges.Apply(db);
        try
        {
            ApplyDesks(plan.Id, input.Desks, placements);
            ApplyAreas(plan.Id, input.Areas, shapes);
            ApplyNewDesks(plan.Id, input.NewDesks, deskChanges.Created);
        }
        catch (DomainValidationException ex)
        {
            return Rejected(ex.Code, ex.Message);
        }

        await ApplyRemovalsAsync(deskChanges, placements, cancellationToken).ConfigureAwait(false);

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

        var deskCount = input.Desks.Count + deskChanges.Created.Count;
        LogLayoutSaved(plan.Id, deskCount, input.Areas.Count);
        if (deskChanges.HasChanges)
        {
            LogDesksChanged(plan.Id, deskChanges.Created.Count, deskChanges.Deleted.Count, deskChanges.Deactivated.Count);
        }

        if (areaChanges.HasChanges)
        {
            LogAreasChanged(plan.Id, areaChanges.Created.Count, areaChanges.Renamed.Count);
        }

        return AdminResult<FloorPlanLayoutSaved>.Ok(new FloorPlanLayoutSaved(
            deskCount, input.Areas.Count, deskChanges.Created.Count, deskChanges.Deleted.Count, deskChanges.Deactivated.Count)
        {
            CreatedAreas = areaChanges.Created.Count,
            RenamedAreas = areaChanges.Renamed.Count,
        });
    }

    // ---- area changes from the editor (T17i, ADR-045) ---------------------------------------------------------------

    /// <summary>
    /// Validates the editor's new and renamed areas with the floor page's rules: a name (trimmed, max length) unique on
    /// the floor ignoring case – also among each other – and only areas of <b>this</b> floor (read from the database) may
    /// be renamed. New areas are appended to the floor's order. Nothing is changed or tracked until <see cref="AreaChanges.Apply"/>.
    /// </summary>
    private async Task<AreaChanges> PrepareAreaChangesAsync(Guid floorId, FloorPlanLayoutInput input, CancellationToken cancellationToken)
    {
        var changes = new AreaChanges();
        if (input.NewAreas.Count == 0 && input.RenameAreas.Count == 0)
        {
            return changes;
        }

        var floorAreas = await db.Areas.Where(a => a.FloorId == floorId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var byId = floorAreas.ToDictionary(a => a.Id);
        var keys = input.NewAreas.Select(a => a.Key).ToList();
        var renameIds = input.RenameAreas.Select(r => r.AreaId).ToList();
        if (keys.Distinct().Count() != keys.Count || renameIds.Distinct().Count() != renameIds.Count || keys.Contains(Guid.Empty))
        {
            return changes.Fail(Rejected("Duplicate", "A desk or area appears more than once in the layout."));
        }

        if (renameIds.Any(id => !byId.ContainsKey(id)))
        {
            return changes.Fail(Rejected("RenameArea.OtherFloor", "Only areas of this floor can be renamed here. Reload the page and try again."));
        }

        // Keys are fresh ids from the editor: one that names an existing area (of any floor) is refused.
        if (await db.Areas.AnyAsync(a => keys.Contains(a.Id), cancellationToken).ConfigureAwait(false))
        {
            return changes.Fail(Rejected("NewArea.KeyTaken", "A new area clashes with an existing one. Reload the page and try again."));
        }

        // The floor's names after the save: renamed areas get their new name, new areas are added.
        var names = floorAreas.ToDictionary(a => a.Id, a => a.Name);
        var newNames = new List<(Guid Key, string Name)>();
        foreach (var rename in input.RenameAreas)
        {
            var name = rename.Name?.Trim() ?? string.Empty;
            if (ValidateAreaName(name) is { } error)
            {
                return changes.Fail(Rejected("RenameArea." + error.Code, $"Area {byId[rename.AreaId].Name}: {error.Message}"));
            }

            names[rename.AreaId] = name;
        }

        foreach (var area in input.NewAreas)
        {
            var name = area.Name?.Trim() ?? string.Empty;
            if (ValidateAreaName(name) is { } error)
            {
                return changes.Fail(Rejected("NewArea." + error.Code, "New area: " + error.Message));
            }

            newNames.Add((area.Key, name));
        }

        var repeated = names.Values.Concat(newNames.Select(n => n.Name))
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (repeated.Count > 0)
        {
            return changes.Fail(Rejected("AreaNameTaken", $"Each area on this floor needs its own name: {CodeList(repeated)} is used more than once."));
        }

        foreach (var rename in input.RenameAreas)
        {
            var area = byId[rename.AreaId];
            if (!string.Equals(area.Name, names[area.Id], StringComparison.Ordinal))
            {
                changes.Renamed.Add((area, names[area.Id]));
            }
        }

        // One area taking over another's current name in the same save (a swap) would trip the unique index halfway.
        var renamedIds = changes.Renamed.Select(r => r.Area.Id).ToHashSet();
        var takenOver = changes.Renamed
            .Where(r => floorAreas.Any(a => a.Id != r.Area.Id && renamedIds.Contains(a.Id) && string.Equals(a.Name, r.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(r => r.Name)
            .ToList();
        if (takenOver.Count > 0)
        {
            return changes.Fail(Rejected(
                "RenameArea.Swap",
                $"{CodeList(takenOver)} is still the name of another area until this save. Rename that area to something else and save first."));
        }

        var sortOrder = floorAreas.Count == 0 ? 0 : floorAreas.Max(a => a.SortOrder);
        foreach (var (key, name) in newNames)
        {
            var area = Area.Create(floorId, name, ++sortOrder);
            changes.Created.Add(area);
            changes.KeyToId[key] = area.Id;
        }

        return changes;
    }

    private static (string Code, string Message)? ValidateAreaName(string name) =>
        name.Length == 0 ? ("Required", "Enter a name.")
        : name.Length > Area.NameMaxLength ? ("TooLong", $"The name can be at most {Area.NameMaxLength} characters.")
        : null;

    private sealed class AreaChanges
    {
        public List<Area> Created { get; } = [];

        public List<(Area Area, string Name)> Renamed { get; } = [];

        public Dictionary<Guid, Guid> KeyToId { get; } = [];

        public HashSet<Guid> CreatedIds => [.. KeyToId.Values];

        public AdminResult<FloorPlanLayoutSaved>? Error { get; private set; }

        public bool HasChanges => Created.Count + Renamed.Count > 0;

        public AreaChanges Fail(AdminResult<FloorPlanLayoutSaved> error)
        {
            Error = error;
            return this;
        }

        /// <summary>The layout with the new areas' keys replaced by their ids.</summary>
        public FloorPlanLayoutInput Remap(FloorPlanLayoutInput input) => KeyToId.Count == 0
            ? input
            : input with
            {
                Areas = [.. input.Areas.Select(a => KeyToId.TryGetValue(a.AreaId, out var id) ? a with { AreaId = id } : a)],
                NewDesks = [.. input.NewDesks.Select(d => KeyToId.TryGetValue(d.AreaId, out var id) ? d with { AreaId = id } : d)],
            };

        public void Apply(IAppDbContext db)
        {
            foreach (var (area, name) in Renamed)
            {
                area.Update(name, area.SortOrder);
            }

            db.Areas.AddRange(Created);
        }
    }

    // ---- desk changes from the editor (T17h, ADR-043) ---------------------------------------------------------------

    /// <summary>
    /// Validates and prepares the editor's desk changes with the same rules as the area pages: new desks go into an area
    /// of <b>this</b> floor (read from the database) with a code unique on the site; only never-booked desks are deleted,
    /// booked ones can only be deactivated. Nothing is tracked when an error is returned.
    /// </summary>
    private async Task<DeskChanges> PrepareDeskChangesAsync(
        Guid floorId,
        Guid siteId,
        FloorPlanLayoutInput input,
        HashSet<Guid> deleteIds,
        HashSet<Guid> deactivateIds,
        HashSet<Guid> createdAreaIds,
        CancellationToken cancellationToken)
    {
        var changes = new DeskChanges();
        if (input.NewDesks.Count == 0 && deleteIds.Count == 0 && deactivateIds.Count == 0)
        {
            return changes;
        }

        var newAreaIds = input.NewDesks.Select(d => d.AreaId).Where(id => !createdAreaIds.Contains(id)).Distinct().ToList();
        var floorAreas = await db.Areas.CountAsync(a => a.FloorId == floorId && newAreaIds.Contains(a.Id), cancellationToken).ConfigureAwait(false);
        if (floorAreas != newAreaIds.Count)
        {
            return changes.Fail(Rejected("NewDesk.OtherFloor", "A new desk must be in an area of this floor. Reload the page and try again."));
        }

        try
        {
            changes.Created.AddRange(input.NewDesks.Select(d => Desk.Create(siteId, d.AreaId, d.Code!)));
        }
        catch (DomainValidationException ex)
        {
            return changes.Fail(Rejected("NewDesk." + ex.Code, "New desk: " + ex.Message));
        }

        var newCodes = changes.Created.Select(d => d.Code).ToList();
        var repeated = newCodes.GroupBy(c => c, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (repeated.Count > 0)
        {
            return changes.Fail(Rejected("NewDesk.DuplicateCode", $"Each new desk needs its own code: {CodeList(repeated)} is used more than once."));
        }

        // Codes are stored upper case (domain), so a plain comparison is case-insensitive.
        var taken = await db.Desks.AsNoTracking()
            .Where(d => d.SiteId == siteId && newCodes.Contains(d.Code))
            .OrderBy(d => d.Code)
            .Select(d => d.Code)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (taken.Count > 0)
        {
            return changes.Fail(Rejected("NewDesk.CodeTaken", $"These codes are already used on this site: {CodeList(taken)}. Nothing was saved."));
        }

        var changedIds = deleteIds.Concat(deactivateIds).ToList();
        var existing = await (
                from d in db.Desks
                join a in db.Areas on d.AreaId equals a.Id
                where a.FloorId == floorId && changedIds.Contains(d.Id)
                select d)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (existing.Count != changedIds.Count)
        {
            return changes.Fail(Rejected("OtherFloor", "The layout contains desks or areas that are not on this floor. Reload the page and try again."));
        }

        var deleteList = deleteIds.ToList();
        var booked = await db.Desks.AsNoTracking()
            .Where(d => deleteList.Contains(d.Id) && db.Bookings.Any(b => b.DeskId == d.Id))
            .OrderBy(d => d.Code)
            .Select(d => d.Code)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (booked.Count > 0)
        {
            return changes.Fail(Rejected(
                "DeleteDesk.HasBookings",
                $"Desks with bookings cannot be deleted (bookings are kept forever): {CodeList(booked)}. Deactivate them instead."));
        }

        changes.Deleted.AddRange(existing.Where(d => deleteIds.Contains(d.Id)));
        changes.Deactivated.AddRange(existing.Where(d => deactivateIds.Contains(d.Id) && d.IsActive));
        return changes;
    }

    private void ApplyNewDesks(Guid planId, IReadOnlyList<NewDeskInput> inputs, List<Desk> created)
    {
        for (var i = 0; i < created.Count; i++)
        {
            var input = inputs[i];
            var placement = FloorPlanDesk.Create(planId, created[i].Id, input.X, input.Y);
            placement.SetShape(input.Width, input.Height, input.Rotation);
            db.Desks.Add(created[i]);
            db.FloorPlanDesks.Add(placement);
        }
    }

    /// <summary>Deleted desks leave with their placements and equipment (tracked, audited); deactivated ones keep their place.</summary>
    private async Task ApplyRemovalsAsync(DeskChanges changes, List<FloorPlanDesk> placements, CancellationToken cancellationToken)
    {
        if (changes.Deleted.Count > 0)
        {
            var ids = changes.Deleted.Select(d => d.Id).ToList();
            db.FloorPlanDesks.RemoveRange(placements.Where(p => ids.Contains(p.DeskId)));
            db.DeskEquipment.RemoveRange(
                await db.DeskEquipment.Where(e => ids.Contains(e.DeskId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            db.Desks.RemoveRange(changes.Deleted);
        }

        foreach (var desk in changes.Deactivated)
        {
            desk.Deactivate(clock.UtcNow);
        }
    }

    private static string CodeList(IReadOnlyList<string> codes) =>
        string.Join(", ", codes.Take(5)) + (codes.Count > 5 ? $" and {codes.Count - 5} more" : string.Empty);

    private sealed class DeskChanges
    {
        public List<Desk> Created { get; } = [];

        public List<Desk> Deleted { get; } = [];

        public List<Desk> Deactivated { get; } = [];

        public AdminResult<FloorPlanLayoutSaved>? Error { get; private set; }

        public bool HasChanges => Created.Count + Deleted.Count + Deactivated.Count > 0;

        public DeskChanges Fail(AdminResult<FloorPlanLayoutSaved> error)
        {
            Error = error;
            return this;
        }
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

        if (!scope.CanAdministerLocations(floor.Path.SiteId))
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Floor plan {FloorPlanId} editor desk changes saved: {CreatedCount} created, {DeletedCount} deleted, {DeactivatedCount} deactivated")]
    private partial void LogDesksChanged(Guid floorPlanId, int createdCount, int deletedCount, int deactivatedCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Floor plan {FloorPlanId} editor area changes saved: {CreatedCount} created, {RenamedCount} renamed")]
    private partial void LogAreasChanged(Guid floorPlanId, int createdCount, int renamedCount);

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
