using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Admin.Locations;

/// <summary>Floors, areas and desks (T11).</summary>
public partial interface ILocationAdminService
{
    Task<AdminResult<FloorDetails>> GetFloorAsync(Guid floorId, CancellationToken cancellationToken = default);

    Task<AdminResult<Guid>> CreateFloorAsync(Guid buildingId, LocationNameInput input, CancellationToken cancellationToken = default);

    Task<AdminResult> UpdateFloorAsync(Guid floorId, LocationNameInput input, string? rowVersion, CancellationToken cancellationToken = default);

    Task<AdminResult> SetFloorActiveAsync(Guid floorId, bool active, CancellationToken cancellationToken = default);

    /// <summary>Deletes a floor without areas; otherwise <see cref="AdminOutcome.Invalid"/>.</summary>
    Task<AdminResult> DeleteFloorAsync(Guid floorId, CancellationToken cancellationToken = default);

    Task<AdminResult<AreaDetails>> GetAreaAsync(Guid areaId, CancellationToken cancellationToken = default);

    Task<AdminResult<Guid>> CreateAreaAsync(Guid floorId, LocationNameInput input, CancellationToken cancellationToken = default);

    Task<AdminResult> UpdateAreaAsync(Guid areaId, LocationNameInput input, string? rowVersion, CancellationToken cancellationToken = default);

    Task<AdminResult> SetAreaActiveAsync(Guid areaId, bool active, CancellationToken cancellationToken = default);

    /// <summary>Deletes an area without desks; otherwise <see cref="AdminOutcome.Invalid"/>.</summary>
    Task<AdminResult> DeleteAreaAsync(Guid areaId, CancellationToken cancellationToken = default);

    Task<AdminResult<DeskDetails>> GetDeskAsync(Guid deskId, CancellationToken cancellationToken = default);

    /// <summary>Adds a desk to <see cref="DeskInput.AreaId"/>. Returns the new desk's id.</summary>
    Task<AdminResult<Guid>> CreateDeskAsync(DeskInput input, CancellationToken cancellationToken = default);

    /// <summary>Adds a range of desks (all or nothing). Returns the number of desks created.</summary>
    Task<AdminResult<int>> CreateDesksAsync(Guid areaId, DeskBulkInput input, CancellationToken cancellationToken = default);

    /// <summary>Updates a desk; it may move to another area on the same site.</summary>
    Task<AdminResult> UpdateDeskAsync(Guid deskId, DeskInput input, string? rowVersion, CancellationToken cancellationToken = default);

    Task<AdminResult> SetDeskActiveAsync(Guid deskId, bool active, CancellationToken cancellationToken = default);

    /// <summary>Turns new bookings for an (active) desk on or off without deactivating it. Idempotent.</summary>
    Task<AdminResult> SetDeskBookableAsync(Guid deskId, bool bookable, CancellationToken cancellationToken = default);

    /// <summary>Deletes a desk that was never booked; otherwise <see cref="AdminOutcome.Invalid"/>.</summary>
    Task<AdminResult> DeleteDeskAsync(Guid deskId, CancellationToken cancellationToken = default);

    /// <summary>All areas of a site (for moving a desk), ordered building → floor → area.</summary>
    Task<AdminResult<IReadOnlyList<AreaOption>>> ListAreaOptionsAsync(Guid siteId, CancellationToken cancellationToken = default);
}

public sealed partial class LocationAdminService
{
    private const string DeskCodeTaken = "Another desk on this site already uses this code.";

    // ---- floors ---------------------------------------------------------------------------------------------------

    public async Task<AdminResult<FloorDetails>> GetFloorAsync(Guid floorId, CancellationToken cancellationToken = default)
    {
        var floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == floorId, cancellationToken).ConfigureAwait(false);
        var path = floor is null ? null : await PathToBuildingAsync(floor.BuildingId, cancellationToken).ConfigureAwait(false);
        var access = CheckSiteId(path?.SiteId, "ViewFloor");
        if (!access.Succeeded)
        {
            return AdminResult<FloorDetails>.From(access);
        }

        var areas = await db.Areas.AsNoTracking()
            .Where(a => a.FloorId == floorId)
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Name)
            .Select(a => new AreaListItem(
                a.Id, a.Name, a.SortOrder, a.IsActive,
                db.Desks.Count(d => d.AreaId == a.Id && d.IsActive),
                !db.Desks.Any(d => d.AreaId == a.Id)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return AdminResult<FloorDetails>.Ok(new FloorDetails(
            floor!.Id, path!, floor.Name, floor.SortOrder, floor.IsActive, RowVersions.Get(db.Floors.Entry(floor)), areas));
    }

    public async Task<AdminResult<Guid>> CreateFloorAsync(Guid buildingId, LocationNameInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var path = await PathToBuildingAsync(buildingId, cancellationToken).ConfigureAwait(false);
        return await CreateNamedAsync(
            db.Floors, path?.SiteId, "CreateFloor", input,
            () => Floor.Create(buildingId, input.Name!, input.SortOrder),
            FloorNameTakenAsync, FloorNameTaken, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> UpdateFloorAsync(Guid floorId, LocationNameInput input, string? rowVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == floorId, cancellationToken).ConfigureAwait(false);
        var siteId = floor is null ? null : await SiteOfBuildingAsync(floor.BuildingId, cancellationToken).ConfigureAwait(false);
        return await UpdateNamedAsync(
            db.Floors, floor, siteId, "UpdateFloor", input, rowVersion,
            f => f.Update(input.Name!, input.SortOrder),
            FloorNameTakenAsync, FloorNameTaken, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> SetFloorActiveAsync(Guid floorId, bool active, CancellationToken cancellationToken = default)
    {
        var floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == floorId, cancellationToken).ConfigureAwait(false);
        var siteId = floor is null ? null : await SiteOfBuildingAsync(floor.BuildingId, cancellationToken).ConfigureAwait(false);
        return await SetActiveCoreAsync(floor, siteId, active, "Floor", cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> DeleteFloorAsync(Guid floorId, CancellationToken cancellationToken = default)
    {
        var floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == floorId, cancellationToken).ConfigureAwait(false);
        var siteId = floor is null ? null : await SiteOfBuildingAsync(floor.BuildingId, cancellationToken).ConfigureAwait(false);

        // The floor plan goes with the floor (only staged: nothing is saved unless the delete is allowed).
        if (floor is not null && await db.FloorPlans.FirstOrDefaultAsync(p => p.FloorId == floorId, cancellationToken).ConfigureAwait(false) is { } plan)
        {
            await FloorPlanRemoval.RemoveAsync(db, plan, cancellationToken).ConfigureAwait(false);
        }

        return await DeleteCoreAsync(
            db.Floors, floor, siteId, "Floor",
            () => db.Areas.AnyAsync(a => a.FloorId == floorId, cancellationToken),
            "The floor has areas. Delete them first, or deactivate the floor instead.", cancellationToken).ConfigureAwait(false);
    }

    // ---- areas ----------------------------------------------------------------------------------------------------

    public async Task<AdminResult<AreaDetails>> GetAreaAsync(Guid areaId, CancellationToken cancellationToken = default)
    {
        var area = await db.Areas.FirstOrDefaultAsync(a => a.Id == areaId, cancellationToken).ConfigureAwait(false);
        var path = area is null ? null : await PathToFloorAsync(area.FloorId, cancellationToken).ConfigureAwait(false);
        var access = CheckSiteId(path?.SiteId, "ViewArea");
        if (!access.Succeeded)
        {
            return AdminResult<AreaDetails>.From(access);
        }

        var desks = await db.Desks.AsNoTracking()
            .Where(d => d.AreaId == areaId)
            .OrderBy(d => d.Code)
            .Select(d => new DeskListItem(d.Id, d.Code, d.Name, d.IsActive, d.IsBookable, !db.Bookings.Any(b => b.DeskId == d.Id)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var equipment = await EquipmentNamesAsync(
            db.DeskEquipment.Where(e => db.Desks.Any(d => d.Id == e.DeskId && d.AreaId == areaId)), cancellationToken).ConfigureAwait(false);
        desks = [.. desks.Select(d => equipment.TryGetValue(d.Id, out var names) ? d with { Equipment = names } : d)];

        return AdminResult<AreaDetails>.Ok(new AreaDetails(
            area!.Id, path!, area.Name, area.SortOrder, area.IsActive, RowVersions.Get(db.Areas.Entry(area)), desks));
    }

    public async Task<AdminResult<Guid>> CreateAreaAsync(Guid floorId, LocationNameInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var path = await PathToFloorAsync(floorId, cancellationToken).ConfigureAwait(false);
        return await CreateNamedAsync(
            db.Areas, path?.SiteId, "CreateArea", input,
            () => Area.Create(floorId, input.Name!, input.SortOrder),
            AreaNameTakenAsync, AreaNameTaken, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> UpdateAreaAsync(Guid areaId, LocationNameInput input, string? rowVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var area = await db.Areas.FirstOrDefaultAsync(a => a.Id == areaId, cancellationToken).ConfigureAwait(false);
        var siteId = area is null ? null : await SiteOfFloorAsync(area.FloorId, cancellationToken).ConfigureAwait(false);
        return await UpdateNamedAsync(
            db.Areas, area, siteId, "UpdateArea", input, rowVersion,
            a => a.Update(input.Name!, input.SortOrder),
            AreaNameTakenAsync, AreaNameTaken, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> SetAreaActiveAsync(Guid areaId, bool active, CancellationToken cancellationToken = default)
    {
        var area = await db.Areas.FirstOrDefaultAsync(a => a.Id == areaId, cancellationToken).ConfigureAwait(false);
        var siteId = area is null ? null : await SiteOfFloorAsync(area.FloorId, cancellationToken).ConfigureAwait(false);
        return await SetActiveCoreAsync(area, siteId, active, "Area", cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> DeleteAreaAsync(Guid areaId, CancellationToken cancellationToken = default)
    {
        var area = await db.Areas.FirstOrDefaultAsync(a => a.Id == areaId, cancellationToken).ConfigureAwait(false);
        var siteId = area is null ? null : await SiteOfFloorAsync(area.FloorId, cancellationToken).ConfigureAwait(false);
        db.FloorPlanAreas.RemoveRange(
            await db.FloorPlanAreas.Where(s => s.AreaId == areaId).ToListAsync(cancellationToken).ConfigureAwait(false));
        return await DeleteCoreAsync(
            db.Areas, area, siteId, "Area",
            () => db.Desks.AnyAsync(d => d.AreaId == areaId, cancellationToken),
            "The area has desks. Delete or move them first, or deactivate the area instead.", cancellationToken).ConfigureAwait(false);
    }

    // ---- desks ----------------------------------------------------------------------------------------------------

    public async Task<AdminResult<DeskDetails>> GetDeskAsync(Guid deskId, CancellationToken cancellationToken = default)
    {
        var desk = await db.Desks.FirstOrDefaultAsync(d => d.Id == deskId, cancellationToken).ConfigureAwait(false);
        var access = CheckSiteId(desk?.SiteId, "ViewDesk");
        if (!access.Succeeded)
        {
            return AdminResult<DeskDetails>.From(access);
        }

        var path = await PathToAreaAsync(desk!.AreaId, cancellationToken).ConfigureAwait(false);
        var tagIds = await db.DeskEquipment.AsNoTracking()
            .Where(e => e.DeskId == deskId)
            .Select(e => e.EquipmentTagId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return AdminResult<DeskDetails>.Ok(new DeskDetails(
            desk.Id, path!, desk.Code, desk.Name, desk.IsBookable, desk.IsActive, RowVersions.Get(db.Desks.Entry(desk)), desk.Note)
        {
            EquipmentTagIds = tagIds,
        });
    }

    public async Task<AdminResult<Guid>> CreateDeskAsync(DeskInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var siteId = await SiteOfAreaAsync(input.AreaId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "CreateDesk", siteId);

        var access = CheckSiteId(siteId, "CreateDesk");
        if (!access.Succeeded)
        {
            return AdminResult<Guid>.From(access);
        }

        Desk desk;
        try
        {
            desk = Desk.Create(siteId!.Value, input.AreaId, input.Code!, input.Name);
            desk.SetNote(input.Note);
        }
        catch (DomainValidationException ex)
        {
            return AdminResult<Guid>.From(Invalid(ex));
        }

        desk.SetBookable(input.IsBookable);
        if (await DeskCodeTakenAsync(desk, cancellationToken).ConfigureAwait(false))
        {
            return AdminResult<Guid>.From(Duplicate(nameof(DeskInput.Code), DeskCodeTaken));
        }

        if (await ApplyEquipmentAsync(desk, input.EquipmentTagIds, isNew: true, cancellationToken).ConfigureAwait(false) is { } equipmentError)
        {
            return AdminResult<Guid>.From(equipmentError);
        }

        db.Desks.Add(desk);
        var saved = await SaveAsync(DeskFieldForConstraint, cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<Guid>.From(saved);
        }

        LogDeskCreated(desk.Id, desk.Code, input.AreaId);
        return AdminResult<Guid>.Ok(desk.Id);
    }

    public async Task<AdminResult<int>> CreateDesksAsync(Guid areaId, DeskBulkInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var siteId = await SiteOfAreaAsync(areaId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "CreateDesks", siteId);

        var access = CheckSiteId(siteId, "CreateDesks");
        if (!access.Succeeded)
        {
            return AdminResult<int>.From(access);
        }

        if (!DeskCodeRange.TryExpand(input.Range, out var codes, out var error))
        {
            LogInvalid("Range.Invalid");
            return AdminResult<int>.From(AdminResult.Invalid(nameof(DeskBulkInput.Range), error));
        }

        List<Desk> desks;
        try
        {
            desks = [.. codes.Select(code => Desk.Create(siteId!.Value, areaId, code))];
        }
        catch (DomainValidationException ex)
        {
            LogInvalid(ex.Code);
            return AdminResult<int>.From(AdminResult.Invalid(nameof(DeskBulkInput.Range), ex.Message));
        }

        var newCodes = desks.Select(d => d.Code).ToList();
        var taken = await db.Desks.AsNoTracking()
            .Where(d => d.SiteId == siteId && newCodes.Contains(d.Code))
            .OrderBy(d => d.Code)
            .Select(d => d.Code)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (taken.Count > 0)
        {
            var list = string.Join(", ", taken.Take(5)) + (taken.Count > 5 ? $" and {taken.Count - 5} more" : string.Empty);
            return AdminResult<int>.From(Duplicate(nameof(DeskBulkInput.Range), $"These codes are already used on this site: {list}. Nothing was added."));
        }

        foreach (var desk in desks)
        {
            desk.SetBookable(input.IsBookable);
        }

        db.Desks.AddRange(desks);
        var saved = await SaveAsync(
            _ => (nameof(DeskBulkInput.Range), "Some of these codes were just taken on this site. Nothing was added."),
            cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<int>.From(saved);
        }

        LogDesksCreated(desks.Count, areaId);
        return AdminResult<int>.Ok(desks.Count);
    }

    public async Task<AdminResult> UpdateDeskAsync(Guid deskId, DeskInput input, string? rowVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var desk = await db.Desks.FirstOrDefaultAsync(d => d.Id == deskId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "UpdateDesk", desk?.SiteId);

        var access = CheckSiteId(desk?.SiteId, "UpdateDesk");
        if (!access.Succeeded)
        {
            return access;
        }

        if (!RowVersions.TrySetOriginal(db.Desks.Entry(desk!), rowVersion))
        {
            return Conflict("UpdateDesk", deskId);
        }

        // The desk's site is fixed (code uniqueness is per site): a move must stay on the same site.
        if (input.AreaId != desk!.AreaId
            && await SiteOfAreaAsync(input.AreaId, cancellationToken).ConfigureAwait(false) != desk.SiteId)
        {
            LogInvalid("AreaId.OtherSite");
            return AdminResult.Invalid(nameof(DeskInput.AreaId), "Select an area on this desk's site.");
        }

        var oldAreaId = desk.AreaId;
        try
        {
            desk.Update(input.AreaId, input.Code!, input.Name, desk.ResourceType, desk.Capacity);
            desk.SetNote(input.Note);
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }

        // A desk moved to another floor leaves its old floor's plan (it must be placed again on the new one).
        if (oldAreaId != input.AreaId && await FloorOfAreaAsync(oldAreaId, cancellationToken).ConfigureAwait(false)
                != await FloorOfAreaAsync(input.AreaId, cancellationToken).ConfigureAwait(false))
        {
            db.FloorPlanDesks.RemoveRange(
                await db.FloorPlanDesks.Where(p => p.DeskId == deskId).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        desk.SetBookable(input.IsBookable);
        if (await DeskCodeTakenAsync(desk, cancellationToken).ConfigureAwait(false))
        {
            return Duplicate(nameof(DeskInput.Code), DeskCodeTaken);
        }

        if (await ApplyEquipmentAsync(desk, input.EquipmentTagIds, isNew: false, cancellationToken).ConfigureAwait(false) is { } equipmentError)
        {
            return equipmentError;
        }

        var saved = await SaveAsync(DeskFieldForConstraint, cancellationToken).ConfigureAwait(false);
        if (saved.Outcome == AdminOutcome.Conflict)
        {
            return Conflict("UpdateDesk", deskId);
        }

        if (saved.Succeeded)
        {
            LogDeskUpdated(deskId);
        }

        return saved;
    }

    public async Task<AdminResult> SetDeskActiveAsync(Guid deskId, bool active, CancellationToken cancellationToken = default)
    {
        var desk = await db.Desks.FirstOrDefaultAsync(d => d.Id == deskId, cancellationToken).ConfigureAwait(false);
        return await SetActiveCoreAsync(desk, desk?.SiteId, active, "Desk", cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> SetDeskBookableAsync(Guid deskId, bool bookable, CancellationToken cancellationToken = default)
    {
        var desk = await db.Desks.FirstOrDefaultAsync(d => d.Id == deskId, cancellationToken).ConfigureAwait(false);
        var action = bookable ? "AllowDeskBooking" : "BlockDeskBooking";
        using var _ = logger.BeginOperation(Module, action, desk?.SiteId);

        var access = CheckSiteId(desk?.SiteId, action);
        if (!access.Succeeded)
        {
            return access;
        }

        if (desk!.IsBookable == bookable)
        {
            return AdminResult.Ok();
        }

        desk.SetBookable(bookable);
        var saved = await SaveAsync(DeskFieldForConstraint, cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogDeskBookableChanged(deskId, bookable);
        }

        return saved.Outcome == AdminOutcome.Conflict ? Conflict(action, deskId) : saved;
    }

    public async Task<AdminResult> DeleteDeskAsync(Guid deskId, CancellationToken cancellationToken = default)
    {
        var desk = await db.Desks.FirstOrDefaultAsync(d => d.Id == deskId, cancellationToken).ConfigureAwait(false);
        db.FloorPlanDesks.RemoveRange(
            await db.FloorPlanDesks.Where(p => p.DeskId == deskId).ToListAsync(cancellationToken).ConfigureAwait(false));
        db.DeskEquipment.RemoveRange(
            await db.DeskEquipment.Where(e => e.DeskId == deskId).ToListAsync(cancellationToken).ConfigureAwait(false));
        return await DeleteCoreAsync(
            db.Desks, desk, desk?.SiteId, "Desk",
            () => db.Bookings.AnyAsync(b => b.DeskId == deskId, cancellationToken),
            "The desk has bookings (bookings are kept forever). Deactivate the desk instead.", cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult<IReadOnlyList<AreaOption>>> ListAreaOptionsAsync(Guid siteId, CancellationToken cancellationToken = default)
    {
        var exists = await db.Sites.AnyAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        var access = CheckSiteId(exists ? siteId : null, "ListAreas");
        if (!access.Succeeded)
        {
            return AdminResult<IReadOnlyList<AreaOption>>.From(access);
        }

        var rows = await (
                from a in db.Areas.AsNoTracking()
                join f in db.Floors on a.FloorId equals f.Id
                join b in db.Buildings on f.BuildingId equals b.Id
                where b.SiteId == siteId
                orderby b.SortOrder, b.Name, f.SortOrder, f.Name, a.SortOrder, a.Name
                select new { a.Id, Building = b.Name, Floor = f.Name, Area = a.Name, Active = a.IsActive && f.IsActive && b.IsActive })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return AdminResult<IReadOnlyList<AreaOption>>.Ok(
            [.. rows.Select(r => new AreaOption(r.Id, $"{r.Building} / {r.Floor} / {r.Area}", r.Active))]);
    }

    // ---- shared cores ---------------------------------------------------------------------------------------------

    private async Task<AdminResult<Guid>> CreateNamedAsync<T>(
        DbSet<T> set,
        Guid? siteId,
        string action,
        LocationNameInput input,
        Func<T> create,
        Func<T, CancellationToken, Task<bool>> nameTaken,
        string nameTakenMessage,
        CancellationToken cancellationToken)
        where T : Entity
    {
        using var _ = logger.BeginOperation(Module, action, siteId);
        var access = CheckSiteId(siteId, action);
        if (!access.Succeeded)
        {
            return AdminResult<Guid>.From(access);
        }

        var invalidOrder = CheckSortOrder(input.SortOrder);
        if (invalidOrder is not null)
        {
            return AdminResult<Guid>.From(invalidOrder);
        }

        T entity;
        try
        {
            entity = create();
        }
        catch (DomainValidationException ex)
        {
            return AdminResult<Guid>.From(Invalid(ex));
        }

        if (await nameTaken(entity, cancellationToken).ConfigureAwait(false))
        {
            return AdminResult<Guid>.From(Duplicate(nameof(LocationNameInput.Name), nameTakenMessage));
        }

        set.Add(entity);
        var saved = await SaveAsync(_ => (nameof(LocationNameInput.Name), nameTakenMessage), cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<Guid>.From(saved);
        }

        LogLocationCreated(typeof(T).Name, entity.Id);
        return AdminResult<Guid>.Ok(entity.Id);
    }

    private async Task<AdminResult> UpdateNamedAsync<T>(
        DbSet<T> set,
        T? entity,
        Guid? siteId,
        string action,
        LocationNameInput input,
        string? rowVersion,
        Action<T> apply,
        Func<T, CancellationToken, Task<bool>> nameTaken,
        string nameTakenMessage,
        CancellationToken cancellationToken)
        where T : Entity
    {
        using var _ = logger.BeginOperation(Module, action, siteId);
        var access = CheckSiteId(entity is null ? null : siteId, action);
        if (!access.Succeeded)
        {
            return access;
        }

        if (!RowVersions.TrySetOriginal(set.Entry(entity!), rowVersion))
        {
            return Conflict(action, entity!.Id);
        }

        var invalidOrder = CheckSortOrder(input.SortOrder);
        if (invalidOrder is not null)
        {
            return invalidOrder;
        }

        try
        {
            apply(entity!);
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }

        if (await nameTaken(entity!, cancellationToken).ConfigureAwait(false))
        {
            return Duplicate(nameof(LocationNameInput.Name), nameTakenMessage);
        }

        var saved = await SaveAsync(_ => (nameof(LocationNameInput.Name), nameTakenMessage), cancellationToken).ConfigureAwait(false);
        if (saved.Outcome == AdminOutcome.Conflict)
        {
            return Conflict(action, entity!.Id);
        }

        if (saved.Succeeded)
        {
            LogLocationUpdated(typeof(T).Name, entity!.Id);
        }

        return saved;
    }

    private async Task<AdminResult> SetActiveCoreAsync(SoftDeletableEntity? entity, Guid? siteId, bool active, string entityType, CancellationToken cancellationToken)
    {
        var action = (active ? "Reactivate" : "Deactivate") + entityType;
        using var _ = logger.BeginOperation(Module, action, siteId);
        var access = CheckSiteId(entity is null ? null : siteId, action);
        if (!access.Succeeded)
        {
            return access;
        }

        if (entity!.IsActive == active)
        {
            return AdminResult.Ok();
        }

        SetActive(entity, active);
        var saved = await SaveAsync(_ => (string.Empty, string.Empty), cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogActiveChanged(entityType, entity.Id, active);
        }

        return saved.Outcome == AdminOutcome.Conflict ? Conflict(action, entity.Id) : saved;
    }

    private async Task<AdminResult> DeleteCoreAsync<T>(
        DbSet<T> set,
        T? entity,
        Guid? siteId,
        string entityType,
        Func<Task<bool>> isReferenced,
        string inUseMessage,
        CancellationToken cancellationToken)
        where T : Entity
    {
        var action = "Delete" + entityType;
        using var _ = logger.BeginOperation(Module, action, siteId);
        var access = CheckSiteId(entity is null ? null : siteId, action);
        if (!access.Succeeded)
        {
            return access;
        }

        if (await isReferenced().ConfigureAwait(false))
        {
            return InUse(action, entity!.Id, inUseMessage);
        }

        set.Remove(entity!);
        return await DeleteSavedAsync(entityType, entity!.Id, cancellationToken).ConfigureAwait(false);
    }

    // ---- lookups --------------------------------------------------------------------------------------------------

    private const string FloorNameTaken = "Another floor in this building already has this name.";
    private const string AreaNameTaken = "Another area on this floor already has this name.";

#pragma warning disable CA1304, CA1311, CA1862 // ToLower() is translated to SQL (LOWER) – culture overloads are not.
    private Task<bool> FloorNameTakenAsync(Floor floor, CancellationToken cancellationToken)
    {
        var name = floor.Name.ToLowerInvariant();
        return db.Floors.AnyAsync(f => f.Id != floor.Id && f.BuildingId == floor.BuildingId && f.Name.ToLower() == name, cancellationToken);
    }

    private Task<bool> AreaNameTakenAsync(Area area, CancellationToken cancellationToken)
    {
        var name = area.Name.ToLowerInvariant();
        return db.Areas.AnyAsync(a => a.Id != area.Id && a.FloorId == area.FloorId && a.Name.ToLower() == name, cancellationToken);
    }
#pragma warning restore CA1304, CA1311, CA1862

    /// <summary>Codes are stored upper case (domain), so a plain comparison is case-insensitive.</summary>
    private Task<bool> DeskCodeTakenAsync(Desk desk, CancellationToken cancellationToken) =>
        db.Desks.AnyAsync(d => d.Id != desk.Id && d.SiteId == desk.SiteId && d.Code == desk.Code, cancellationToken);

    private static (string Field, string Message) DeskFieldForConstraint(string? constraint) =>
        constraint?.Contains("equipment", StringComparison.OrdinalIgnoreCase) == true
            ? (nameof(DeskInput.EquipmentTagIds), "The desk's equipment was just changed by someone else. Reload the page and try again.")
            : (nameof(DeskInput.Code), DeskCodeTaken);

    /// <summary>
    /// Sets the desk's equipment tags to <paramref name="tagIds"/> (tracked adds/removes, audited). Every tag must belong to
    /// the desk's site; a tag that is not on the desk yet must be active (inactive ones may stay). <c>null</c> = unchanged.
    /// </summary>
    private async Task<AdminResult?> ApplyEquipmentAsync(Desk desk, IReadOnlyList<Guid>? tagIds, bool isNew, CancellationToken cancellationToken)
    {
        if (tagIds is null)
        {
            return null;
        }

        var wanted = tagIds.ToHashSet();
        var tags = wanted.Count == 0
            ? []
            : await db.EquipmentTags.AsNoTracking()
                .Where(t => wanted.Contains(t.Id))
                .Select(t => new TagRef(t.Id, t.SiteId, t.IsActive))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        if (tags.Count != wanted.Count || tags.Any(t => t.SiteId != desk.SiteId))
        {
            LogInvalid("EquipmentTagIds.OtherSite");
            return AdminResult.Invalid(nameof(DeskInput.EquipmentTagIds), "Select equipment from this desk's site.");
        }

        var current = isNew
            ? []
            : await db.DeskEquipment.Where(e => e.DeskId == desk.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var currentIds = current.Select(e => e.EquipmentTagId).ToHashSet();
        if (tags.Any(t => !t.IsActive && !currentIds.Contains(t.Id)))
        {
            LogInvalid("EquipmentTagIds.Inactive");
            return AdminResult.Invalid(nameof(DeskInput.EquipmentTagIds), "Inactive equipment tags cannot be added to a desk.");
        }

        db.DeskEquipment.RemoveRange(current.Where(e => !wanted.Contains(e.EquipmentTagId)));
        db.DeskEquipment.AddRange(wanted.Where(id => !currentIds.Contains(id)).Select(id => DeskEquipment.Create(desk.Id, id)));
        return null;
    }

    private sealed record TagRef(Guid Id, Guid SiteId, bool IsActive);

    /// <summary>Names of the active tags per desk for the given assignments, in display order.</summary>
    private async Task<Dictionary<Guid, IReadOnlyList<string>>> EquipmentNamesAsync(IQueryable<DeskEquipment> assignments, CancellationToken cancellationToken)
    {
        var rows = await (
                from e in assignments.AsNoTracking()
                join t in db.EquipmentTags on e.EquipmentTagId equals t.Id
                where t.IsActive
                orderby t.SortOrder, t.Name
                select new { e.DeskId, t.Name })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.GroupBy(r => r.DeskId).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(r => r.Name)]);
    }

    private Task<Guid?> SiteOfBuildingAsync(Guid buildingId, CancellationToken cancellationToken) =>
        db.Buildings.Where(b => b.Id == buildingId).Select(b => (Guid?)b.SiteId).FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> SiteOfFloorAsync(Guid floorId, CancellationToken cancellationToken) =>
        (from f in db.Floors
         where f.Id == floorId
         join b in db.Buildings on f.BuildingId equals b.Id
         select (Guid?)b.SiteId).FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> FloorOfAreaAsync(Guid areaId, CancellationToken cancellationToken) =>
        db.Areas.Where(a => a.Id == areaId).Select(a => (Guid?)a.FloorId).FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> SiteOfAreaAsync(Guid areaId, CancellationToken cancellationToken) =>
        (from a in db.Areas
         where a.Id == areaId
         join f in db.Floors on a.FloorId equals f.Id
         join b in db.Buildings on f.BuildingId equals b.Id
         select (Guid?)b.SiteId).FirstOrDefaultAsync(cancellationToken);

    // Paths: all arguments are passed explicitly (expression trees cannot use optional parameters).
    private Task<LocationPath> PathToSiteAsync(Guid siteId, CancellationToken cancellationToken) =>
        db.Sites.AsNoTracking()
            .Where(s => s.Id == siteId)
            .Select(s => new LocationPath(s.Id, s.Name, null, null, null, null, null, null, s.IsActive ? null : s.Name))
            .FirstAsync(cancellationToken);

    private Task<LocationPath?> PathToBuildingAsync(Guid buildingId, CancellationToken cancellationToken) =>
        (from b in db.Buildings.AsNoTracking()
         where b.Id == buildingId
         join s in db.Sites on b.SiteId equals s.Id
         select new LocationPath(
             s.Id, s.Name, b.Id, b.Name, null, null, null, null,
             !s.IsActive ? s.Name : !b.IsActive ? b.Name : null)).FirstOrDefaultAsync(cancellationToken);

    private Task<LocationPath?> PathToFloorAsync(Guid floorId, CancellationToken cancellationToken) =>
        (from f in db.Floors.AsNoTracking()
         where f.Id == floorId
         join b in db.Buildings on f.BuildingId equals b.Id
         join s in db.Sites on b.SiteId equals s.Id
         select new LocationPath(
             s.Id, s.Name, b.Id, b.Name, f.Id, f.Name, null, null,
             !s.IsActive ? s.Name : !b.IsActive ? b.Name : !f.IsActive ? f.Name : null)).FirstOrDefaultAsync(cancellationToken);

    private Task<LocationPath?> PathToAreaAsync(Guid areaId, CancellationToken cancellationToken) =>
        (from a in db.Areas.AsNoTracking()
         where a.Id == areaId
         join f in db.Floors on a.FloorId equals f.Id
         join b in db.Buildings on f.BuildingId equals b.Id
         join s in db.Sites on b.SiteId equals s.Id
         select new LocationPath(
             s.Id, s.Name, b.Id, b.Name, f.Id, f.Name, a.Id, a.Name,
             !s.IsActive ? s.Name : !b.IsActive ? b.Name : !f.IsActive ? f.Name : !a.IsActive ? a.Name : null)).FirstOrDefaultAsync(cancellationToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "{EntityType} {EntityId} created")]
    private partial void LogLocationCreated(string entityType, Guid entityId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{EntityType} {EntityId} updated")]
    private partial void LogLocationUpdated(string entityType, Guid entityId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Desk {DeskId} ({DeskCode}) created in area {AreaId}")]
    private partial void LogDeskCreated(Guid deskId, string deskCode, Guid areaId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{DeskCount} desks created in area {AreaId}")]
    private partial void LogDesksCreated(int deskCount, Guid areaId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Desk {DeskId} updated")]
    private partial void LogDeskUpdated(Guid deskId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Desk {DeskId} bookable set to {IsBookable}")]
    private partial void LogDeskBookableChanged(Guid deskId, bool isBookable);
}
