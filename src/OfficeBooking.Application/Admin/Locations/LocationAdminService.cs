using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Admin.Locations;

/// <summary>
/// Administration of sites and buildings (T10). Every operation is checked against <see cref="IAccessScope"/> with the
/// site id read from the database: Global Admins manage every site and alone may create sites; Site Admins manage
/// their own sites and the buildings on them. Entities are deactivated, never deleted (ADR-011).
/// </summary>
public interface ILocationAdminService
{
    /// <summary>Sites in scope, ordered by name. Inactive sites only when <paramref name="includeInactive"/>.</summary>
    Task<IReadOnlyList<SiteListItem>> ListSitesAsync(bool includeInactive, CancellationToken cancellationToken = default);

    Task<AdminResult<SiteDetails>> GetSiteAsync(Guid siteId, CancellationToken cancellationToken = default);

    /// <summary>Global Admin only. Returns the new site's id.</summary>
    Task<AdminResult<Guid>> CreateSiteAsync(SiteInput input, CancellationToken cancellationToken = default);

    Task<AdminResult> UpdateSiteAsync(Guid siteId, SiteInput input, string? rowVersion, CancellationToken cancellationToken = default);

    /// <summary>Deactivates (<paramref name="active"/> = false) or reactivates a site. Idempotent.</summary>
    Task<AdminResult> SetSiteActiveAsync(Guid siteId, bool active, CancellationToken cancellationToken = default);

    Task<AdminResult<BuildingDetails>> GetBuildingAsync(Guid buildingId, CancellationToken cancellationToken = default);

    /// <summary>Adds a building to <paramref name="siteId"/>. Returns the new building's id.</summary>
    Task<AdminResult<Guid>> CreateBuildingAsync(Guid siteId, BuildingInput input, CancellationToken cancellationToken = default);

    Task<AdminResult> UpdateBuildingAsync(Guid buildingId, BuildingInput input, string? rowVersion, CancellationToken cancellationToken = default);

    /// <summary>Deactivates or reactivates a building. Idempotent.</summary>
    Task<AdminResult> SetBuildingActiveAsync(Guid buildingId, bool active, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ILocationAdminService"/>
public sealed partial class LocationAdminService(
    IAppDbContext db,
    IAccessScope scope,
    IClock clock,
    ILogger<LocationAdminService> logger) : ILocationAdminService
{
    private const string Module = "Admin";

    public async Task<IReadOnlyList<SiteListItem>> ListSitesAsync(bool includeInactive, CancellationToken cancellationToken = default)
    {
        var sites = db.Sites.AsNoTracking().WhereAdministrable(scope, s => s.Id);
        if (!includeInactive)
        {
            sites = sites.Where(s => s.IsActive);
        }

        return await sites
            .OrderBy(s => s.Name)
            .Select(s => new SiteListItem(
                s.Id, s.Name, s.Code, s.TimeZoneId, s.IsActive,
                db.Buildings.Count(b => b.SiteId == s.Id && b.IsActive)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AdminResult<SiteDetails>> GetSiteAsync(Guid siteId, CancellationToken cancellationToken = default)
    {
        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        var access = CheckSite(site);
        if (!access.Succeeded)
        {
            return AdminResult<SiteDetails>.From(access);
        }

        var buildings = await db.Buildings.AsNoTracking()
            .Where(b => b.SiteId == siteId)
            .OrderBy(b => b.SortOrder).ThenBy(b => b.Name)
            .Select(b => new BuildingListItem(
                b.Id, b.Name, b.SortOrder, b.IsActive,
                db.Floors.Count(f => f.BuildingId == b.Id && f.IsActive)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return AdminResult<SiteDetails>.Ok(new SiteDetails(
            site!.Id, site.Name, site.Code, site.TimeZoneId, site.Address, site.IsActive, site.DeactivatedAt,
            RowVersions.Get(db.Sites.Entry(site)), buildings));
    }

    public async Task<AdminResult<Guid>> CreateSiteAsync(SiteInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var _ = logger.BeginOperation(Module, "CreateSite");

        if (!scope.IsGlobalAdmin)
        {
            LogForbidden("CreateSite", null);
            return AdminResult<Guid>.From(AdminResult.Forbidden());
        }

        Site site;
        try
        {
            site = Site.Create(input.Name!, input.Code!, input.TimeZoneId!, input.Address);
        }
        catch (DomainValidationException ex)
        {
            return AdminResult<Guid>.From(Invalid(ex));
        }

        var duplicate = await CheckSiteUniqueAsync(site, cancellationToken).ConfigureAwait(false);
        if (duplicate is not null)
        {
            return AdminResult<Guid>.From(duplicate);
        }

        db.Sites.Add(site);
        var saved = await SaveAsync(SiteFieldForConstraint, cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<Guid>.From(saved);
        }

        LogSiteCreated(site.Id, site.Code);
        return AdminResult<Guid>.Ok(site.Id);
    }

    public async Task<AdminResult> UpdateSiteAsync(Guid siteId, SiteInput input, string? rowVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var _ = logger.BeginOperation(Module, "UpdateSite", siteId);

        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        var access = CheckSite(site, "UpdateSite");
        if (!access.Succeeded)
        {
            return access;
        }

        if (!RowVersions.TrySetOriginal(db.Sites.Entry(site!), rowVersion))
        {
            return Conflict("UpdateSite", siteId);
        }

        try
        {
            site!.Update(input.Name!, input.Code!, input.TimeZoneId!, input.Address);
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }

        var duplicate = await CheckSiteUniqueAsync(site, cancellationToken).ConfigureAwait(false);
        if (duplicate is not null)
        {
            return duplicate;
        }

        var saved = await SaveAsync(SiteFieldForConstraint, cancellationToken).ConfigureAwait(false);
        if (saved.Outcome == AdminOutcome.Conflict)
        {
            return Conflict("UpdateSite", siteId);
        }

        if (saved.Succeeded)
        {
            LogSiteUpdated(siteId);
        }

        return saved;
    }

    public async Task<AdminResult> SetSiteActiveAsync(Guid siteId, bool active, CancellationToken cancellationToken = default)
    {
        var action = active ? "ReactivateSite" : "DeactivateSite";
        using var _ = logger.BeginOperation(Module, action, siteId);

        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        var access = CheckSite(site, action);
        if (!access.Succeeded)
        {
            return access;
        }

        if (site!.IsActive == active)
        {
            return AdminResult.Ok();
        }

        SetActive(site, active);
        var saved = await SaveAsync(SiteFieldForConstraint, cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogActiveChanged("Site", siteId, active);
        }

        return saved.Outcome == AdminOutcome.Conflict ? Conflict(action, siteId) : saved;
    }

    public async Task<AdminResult<BuildingDetails>> GetBuildingAsync(Guid buildingId, CancellationToken cancellationToken = default)
    {
        var building = await db.Buildings.FirstOrDefaultAsync(b => b.Id == buildingId, cancellationToken).ConfigureAwait(false);
        var access = CheckBuilding(building);
        if (!access.Succeeded)
        {
            return AdminResult<BuildingDetails>.From(access);
        }

        var siteName = await db.Sites.AsNoTracking()
            .Where(s => s.Id == building!.SiteId)
            .Select(s => s.Name)
            .FirstAsync(cancellationToken)
            .ConfigureAwait(false);

        return AdminResult<BuildingDetails>.Ok(new BuildingDetails(
            building!.Id, building.SiteId, siteName, building.Name, building.SortOrder, building.IsActive,
            RowVersions.Get(db.Buildings.Entry(building))));
    }

    public async Task<AdminResult<Guid>> CreateBuildingAsync(Guid siteId, BuildingInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var _ = logger.BeginOperation(Module, "CreateBuilding", siteId);

        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        var access = CheckSite(site, "CreateBuilding");
        if (!access.Succeeded)
        {
            return AdminResult<Guid>.From(access);
        }

        var invalidOrder = CheckSortOrder(input.SortOrder);
        if (invalidOrder is not null)
        {
            return AdminResult<Guid>.From(invalidOrder);
        }

        Building building;
        try
        {
            building = Building.Create(site!.Id, input.Name!, input.SortOrder);
        }
        catch (DomainValidationException ex)
        {
            return AdminResult<Guid>.From(Invalid(ex));
        }

        var duplicate = await CheckBuildingUniqueAsync(building, cancellationToken).ConfigureAwait(false);
        if (duplicate is not null)
        {
            return AdminResult<Guid>.From(duplicate);
        }

        db.Buildings.Add(building);
        var saved = await SaveAsync(BuildingFieldForConstraint, cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<Guid>.From(saved);
        }

        LogBuildingCreated(building.Id, siteId);
        return AdminResult<Guid>.Ok(building.Id);
    }

    public async Task<AdminResult> UpdateBuildingAsync(Guid buildingId, BuildingInput input, string? rowVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var building = await db.Buildings.FirstOrDefaultAsync(b => b.Id == buildingId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "UpdateBuilding", building?.SiteId);

        var access = CheckBuilding(building, "UpdateBuilding");
        if (!access.Succeeded)
        {
            return access;
        }

        if (!RowVersions.TrySetOriginal(db.Buildings.Entry(building!), rowVersion))
        {
            return Conflict("UpdateBuilding", buildingId);
        }

        var invalidOrder = CheckSortOrder(input.SortOrder);
        if (invalidOrder is not null)
        {
            return invalidOrder;
        }

        try
        {
            building!.Update(input.Name!, input.SortOrder);
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }

        var duplicate = await CheckBuildingUniqueAsync(building, cancellationToken).ConfigureAwait(false);
        if (duplicate is not null)
        {
            return duplicate;
        }

        var saved = await SaveAsync(BuildingFieldForConstraint, cancellationToken).ConfigureAwait(false);
        if (saved.Outcome == AdminOutcome.Conflict)
        {
            return Conflict("UpdateBuilding", buildingId);
        }

        if (saved.Succeeded)
        {
            LogBuildingUpdated(buildingId);
        }

        return saved;
    }

    public async Task<AdminResult> SetBuildingActiveAsync(Guid buildingId, bool active, CancellationToken cancellationToken = default)
    {
        var action = active ? "ReactivateBuilding" : "DeactivateBuilding";
        var building = await db.Buildings.FirstOrDefaultAsync(b => b.Id == buildingId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, action, building?.SiteId);

        var access = CheckBuilding(building, action);
        if (!access.Succeeded)
        {
            return access;
        }

        if (building!.IsActive == active)
        {
            return AdminResult.Ok();
        }

        SetActive(building, active);
        var saved = await SaveAsync(BuildingFieldForConstraint, cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogActiveChanged("Building", buildingId, active);
        }

        return saved.Outcome == AdminOutcome.Conflict ? Conflict(action, buildingId) : saved;
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private AdminResult CheckSite(Site? site, string? action = null)
    {
        if (site is null)
        {
            return AdminResult.NotFound();
        }

        if (!scope.CanAdministerSite(site.Id))
        {
            LogForbidden(action ?? "ViewSite", site.Id);
            return AdminResult.Forbidden();
        }

        return AdminResult.Ok();
    }

    private AdminResult CheckBuilding(Building? building, string? action = null)
    {
        if (building is null)
        {
            return AdminResult.NotFound();
        }

        if (!scope.CanAdministerSite(building.SiteId))
        {
            LogForbidden(action ?? "ViewBuilding", building.SiteId);
            return AdminResult.Forbidden();
        }

        return AdminResult.Ok();
    }

    private void SetActive(SoftDeletableEntity entity, bool active)
    {
        if (active)
        {
            entity.Reactivate();
        }
        else
        {
            entity.Deactivate(clock.UtcNow);
        }
    }

    /// <summary>Case-insensitive pre-check; the unique indexes catch races (<see cref="SaveAsync"/>).</summary>
    private async Task<AdminResult?> CheckSiteUniqueAsync(Site site, CancellationToken cancellationToken)
    {
        if (await db.Sites.AnyAsync(s => s.Id != site.Id && s.Code == site.Code, cancellationToken).ConfigureAwait(false))
        {
            return Duplicate(nameof(SiteInput.Code), "Another site already uses this code.");
        }

        var name = site.Name.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // ToLower() is translated to SQL (LOWER) – culture overloads are not.
        if (await db.Sites.AnyAsync(s => s.Id != site.Id && s.Name.ToLower() == name, cancellationToken).ConfigureAwait(false))
#pragma warning restore CA1304, CA1311, CA1862
        {
            return Duplicate(nameof(SiteInput.Name), "Another site already has this name.");
        }

        return null;
    }

    private async Task<AdminResult?> CheckBuildingUniqueAsync(Building building, CancellationToken cancellationToken)
    {
        var name = building.Name.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // ToLower() is translated to SQL (LOWER) – culture overloads are not.
        var exists = await db.Buildings
            .AnyAsync(b => b.Id != building.Id && b.SiteId == building.SiteId && b.Name.ToLower() == name, cancellationToken)
            .ConfigureAwait(false);
#pragma warning restore CA1304, CA1311, CA1862
        return exists ? Duplicate(nameof(BuildingInput.Name), "Another building on this site already has this name.") : null;
    }

    private static AdminResult? CheckSortOrder(int sortOrder) =>
        sortOrder is < LocationSortOrder.Min or > LocationSortOrder.Max
            ? AdminResult.Invalid(nameof(BuildingInput.SortOrder), $"Sort order must be between {LocationSortOrder.Min} and {LocationSortOrder.Max}.")
            : null;

    private async Task<AdminResult> SaveAsync(Func<string?, (string Field, string Message)> uniqueField, CancellationToken cancellationToken)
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
        catch (UniqueConstraintViolationException ex)
        {
            var (field, message) = uniqueField(ex.ConstraintName);
            return Duplicate(field, message);
        }
    }

    private static (string Field, string Message) SiteFieldForConstraint(string? constraint) =>
        constraint?.Contains("code", StringComparison.OrdinalIgnoreCase) == true
            ? (nameof(SiteInput.Code), "Another site already uses this code.")
            : (nameof(SiteInput.Name), "Another site already has this name.");

    private static (string Field, string Message) BuildingFieldForConstraint(string? constraint) =>
        (nameof(BuildingInput.Name), "Another building on this site already has this name.");

    private AdminResult Invalid(DomainValidationException ex)
    {
        var dot = ex.Code.IndexOf('.', StringComparison.Ordinal);
        var field = dot > 0 ? ex.Code[..dot] : string.Empty;
        LogInvalid(ex.Code);
        return AdminResult.Invalid(field, ex.Message);
    }

    private AdminResult Duplicate(string field, string message)
    {
        LogDuplicate(field);
        return AdminResult.Invalid(field, message);
    }

    private AdminResult Conflict(string action, Guid id)
    {
        LogConflict(action, id);
        return AdminResult.Conflict();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Site {CreatedSiteId} ({SiteCode}) created")]
    private partial void LogSiteCreated(Guid createdSiteId, string siteCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Site {ChangedSiteId} updated")]
    private partial void LogSiteUpdated(Guid changedSiteId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Building {BuildingId} created on site {ParentSiteId}")]
    private partial void LogBuildingCreated(Guid buildingId, Guid parentSiteId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Building {BuildingId} updated")]
    private partial void LogBuildingUpdated(Guid buildingId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{EntityType} {EntityId} active set to {IsActive}")]
    private partial void LogActiveChanged(string entityType, Guid entityId, bool isActive);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid? targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin input rejected: {ValidationCode}")]
    private partial void LogInvalid(string validationCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin input rejected: duplicate {Field}")]
    private partial void LogDuplicate(string field);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} on {EntityId} rejected: changed by someone else (stale row version)")]
    private partial void LogConflict(string adminAction, Guid entityId);
}
