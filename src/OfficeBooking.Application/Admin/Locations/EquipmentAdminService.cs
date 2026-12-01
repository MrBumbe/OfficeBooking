using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Admin.Locations;

/// <summary>Editable fields of an equipment tag (name unique per site, case-insensitive).</summary>
public sealed record EquipmentTagInput(string? Name, int SortOrder);

/// <summary>A tag in the site's equipment list. <see cref="DeskCount"/>: desks tagged with it (any state).</summary>
public sealed record EquipmentTagListItem(Guid Id, string Name, int SortOrder, bool IsActive, int DeskCount)
{
    /// <summary>A tag no desk uses may be deleted; a used one is deactivated instead.</summary>
    public bool CanDelete => DeskCount == 0;
}

/// <summary>The equipment list of a site.</summary>
public sealed record SiteEquipment(Guid SiteId, string SiteName, IReadOnlyList<EquipmentTagListItem> Tags);

/// <summary>A tag for the edit form.</summary>
public sealed record EquipmentTagDetails(Guid Id, Guid SiteId, string SiteName, string Name, int SortOrder, bool IsActive, string RowVersion);

/// <summary>A tag that can be ticked on the desk form.</summary>
public sealed record EquipmentOption(Guid Id, string Name, bool IsActive);

/// <summary>
/// Per-site equipment tags (T17f, ADR-041). Same access as the location hierarchy (ADR-053): Global Admins and Site Admins
/// of the site (<c>CanAdministerLocations</c>), with the site read from the database.
/// Tags are deleted while no desk uses them, otherwise deactivated. Desks are tagged through
/// <see cref="ILocationAdminService.CreateDeskAsync"/>/<see cref="ILocationAdminService.UpdateDeskAsync"/>.
/// </summary>
public interface IEquipmentAdminService
{
    Task<AdminResult<SiteEquipment>> ListTagsAsync(Guid siteId, CancellationToken cancellationToken = default);

    /// <summary>All tags of a site (active first is up to the caller), ordered for display – for the desk form.</summary>
    Task<AdminResult<IReadOnlyList<EquipmentOption>>> ListOptionsAsync(Guid siteId, CancellationToken cancellationToken = default);

    Task<AdminResult<EquipmentTagDetails>> GetTagAsync(Guid tagId, CancellationToken cancellationToken = default);

    Task<AdminResult<Guid>> CreateTagAsync(Guid siteId, EquipmentTagInput input, CancellationToken cancellationToken = default);

    Task<AdminResult> UpdateTagAsync(Guid tagId, EquipmentTagInput input, string? rowVersion, CancellationToken cancellationToken = default);

    /// <summary>Deactivates or reactivates a tag. Idempotent.</summary>
    Task<AdminResult> SetTagActiveAsync(Guid tagId, bool active, CancellationToken cancellationToken = default);

    /// <summary>Deletes a tag no desk uses; otherwise <see cref="AdminOutcome.Invalid"/> (deactivate it instead).</summary>
    Task<AdminResult> DeleteTagAsync(Guid tagId, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IEquipmentAdminService"/>
public sealed partial class EquipmentAdminService(
    IAppDbContext db,
    IAccessScope scope,
    IClock clock,
    ILogger<EquipmentAdminService> logger) : IEquipmentAdminService
{
    private const string Module = "Admin";
    private const string NameTaken = "Another equipment tag on this site already has this name.";

    public async Task<AdminResult<SiteEquipment>> ListTagsAsync(Guid siteId, CancellationToken cancellationToken = default)
    {
        var site = await db.Sites.AsNoTracking()
            .Where(s => s.Id == siteId)
            .Select(s => new { s.Id, s.Name })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var access = Check(site?.Id, "ViewEquipment");
        if (!access.Succeeded)
        {
            return AdminResult<SiteEquipment>.From(access);
        }

        var tags = await db.EquipmentTags.AsNoTracking()
            .Where(t => t.SiteId == siteId)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
            .Select(t => new EquipmentTagListItem(
                t.Id, t.Name, t.SortOrder, t.IsActive, db.DeskEquipment.Count(e => e.EquipmentTagId == t.Id)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return AdminResult<SiteEquipment>.Ok(new SiteEquipment(site!.Id, site.Name, tags));
    }

    public async Task<AdminResult<IReadOnlyList<EquipmentOption>>> ListOptionsAsync(Guid siteId, CancellationToken cancellationToken = default)
    {
        var exists = await db.Sites.AnyAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        var access = Check(exists ? siteId : null, "ViewEquipment");
        if (!access.Succeeded)
        {
            return AdminResult<IReadOnlyList<EquipmentOption>>.From(access);
        }

        var options = await db.EquipmentTags.AsNoTracking()
            .Where(t => t.SiteId == siteId)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
            .Select(t => new EquipmentOption(t.Id, t.Name, t.IsActive))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return AdminResult<IReadOnlyList<EquipmentOption>>.Ok(options);
    }

    public async Task<AdminResult<EquipmentTagDetails>> GetTagAsync(Guid tagId, CancellationToken cancellationToken = default)
    {
        var tag = await db.EquipmentTags.FirstOrDefaultAsync(t => t.Id == tagId, cancellationToken).ConfigureAwait(false);
        var access = Check(tag?.SiteId, "ViewEquipment");
        if (!access.Succeeded)
        {
            return AdminResult<EquipmentTagDetails>.From(access);
        }

        var siteName = await db.Sites.Where(s => s.Id == tag!.SiteId).Select(s => s.Name).FirstAsync(cancellationToken).ConfigureAwait(false);
        return AdminResult<EquipmentTagDetails>.Ok(new EquipmentTagDetails(
            tag!.Id, tag.SiteId, siteName, tag.Name, tag.SortOrder, tag.IsActive, RowVersions.Get(db.EquipmentTags.Entry(tag))));
    }

    public async Task<AdminResult<Guid>> CreateTagAsync(Guid siteId, EquipmentTagInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var _ = logger.BeginOperation(Module, "CreateEquipmentTag", siteId);
        var exists = await db.Sites.AnyAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        var access = Check(exists ? siteId : null, "CreateEquipmentTag");
        if (!access.Succeeded)
        {
            return AdminResult<Guid>.From(access);
        }

        if (CheckSortOrder(input.SortOrder) is { } invalidOrder)
        {
            return AdminResult<Guid>.From(invalidOrder);
        }

        EquipmentTag tag;
        try
        {
            tag = EquipmentTag.Create(siteId, input.Name!, input.SortOrder);
        }
        catch (DomainValidationException ex)
        {
            return AdminResult<Guid>.From(Invalid(ex));
        }

        if (await NameTakenAsync(tag, cancellationToken).ConfigureAwait(false))
        {
            return AdminResult<Guid>.From(Duplicate());
        }

        db.EquipmentTags.Add(tag);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<Guid>.From(saved);
        }

        LogTagChanged(tag.Id, "created");
        return AdminResult<Guid>.Ok(tag.Id);
    }

    public async Task<AdminResult> UpdateTagAsync(Guid tagId, EquipmentTagInput input, string? rowVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var tag = await db.EquipmentTags.FirstOrDefaultAsync(t => t.Id == tagId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "UpdateEquipmentTag", tag?.SiteId);
        var access = Check(tag?.SiteId, "UpdateEquipmentTag");
        if (!access.Succeeded)
        {
            return access;
        }

        if (!RowVersions.TrySetOriginal(db.EquipmentTags.Entry(tag!), rowVersion))
        {
            return Conflict("UpdateEquipmentTag", tagId);
        }

        if (CheckSortOrder(input.SortOrder) is { } invalidOrder)
        {
            return invalidOrder;
        }

        try
        {
            tag!.Update(input.Name!, input.SortOrder);
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }

        if (await NameTakenAsync(tag, cancellationToken).ConfigureAwait(false))
        {
            return Duplicate();
        }

        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Outcome == AdminOutcome.Conflict)
        {
            return Conflict("UpdateEquipmentTag", tagId);
        }

        if (saved.Succeeded)
        {
            LogTagChanged(tagId, "updated");
        }

        return saved;
    }

    public async Task<AdminResult> SetTagActiveAsync(Guid tagId, bool active, CancellationToken cancellationToken = default)
    {
        var action = active ? "ReactivateEquipmentTag" : "DeactivateEquipmentTag";
        var tag = await db.EquipmentTags.FirstOrDefaultAsync(t => t.Id == tagId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, action, tag?.SiteId);
        var access = Check(tag?.SiteId, action);
        if (!access.Succeeded)
        {
            return access;
        }

        if (tag!.IsActive == active)
        {
            return AdminResult.Ok();
        }

        if (active)
        {
            tag.Reactivate();
        }
        else
        {
            tag.Deactivate(clock.UtcNow);
        }

        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogTagChanged(tagId, active ? "reactivated" : "deactivated");
        }

        return saved.Outcome == AdminOutcome.Conflict ? Conflict(action, tagId) : saved;
    }

    public async Task<AdminResult> DeleteTagAsync(Guid tagId, CancellationToken cancellationToken = default)
    {
        var tag = await db.EquipmentTags.FirstOrDefaultAsync(t => t.Id == tagId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "DeleteEquipmentTag", tag?.SiteId);
        var access = Check(tag?.SiteId, "DeleteEquipmentTag");
        if (!access.Succeeded)
        {
            return access;
        }

        if (await db.DeskEquipment.AnyAsync(e => e.EquipmentTagId == tagId, cancellationToken).ConfigureAwait(false))
        {
            LogInUse(tagId);
            return AdminResult.Invalid(string.Empty, "Desks use this equipment tag. Deactivate it instead (the desks keep it).");
        }

        db.EquipmentTags.Remove(tag!);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogTagChanged(tagId, "deleted");
        }

        return saved;
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private AdminResult Check(Guid? siteId, string action)
    {
        if (siteId is null)
        {
            return AdminResult.NotFound();
        }

        if (!scope.CanAdministerLocations(siteId.Value))
        {
            using var _ = logger.BeginOperation(Module, action, siteId);
            LogForbidden(action, siteId);
            return AdminResult.Forbidden();
        }

        return AdminResult.Ok();
    }

#pragma warning disable CA1304, CA1311, CA1862 // ToLower() is translated to SQL (LOWER) – culture overloads are not.
    private Task<bool> NameTakenAsync(EquipmentTag tag, CancellationToken cancellationToken)
    {
        var name = tag.Name.ToLowerInvariant();
        return db.EquipmentTags.AnyAsync(t => t.Id != tag.Id && t.SiteId == tag.SiteId && t.Name.ToLower() == name, cancellationToken);
    }
#pragma warning restore CA1304, CA1311, CA1862

    private static AdminResult? CheckSortOrder(int sortOrder) =>
        sortOrder is < LocationSortOrder.Min or > LocationSortOrder.Max
            ? AdminResult.Invalid(nameof(EquipmentTagInput.SortOrder), $"Sort order must be between {LocationSortOrder.Min} and {LocationSortOrder.Max}.")
            : null;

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
        catch (UniqueConstraintViolationException)
        {
            return Duplicate();
        }
        catch (ReferenceConstraintViolationException)
        {
            // A desk was tagged between the pre-check and the delete.
            LogInUse(null);
            return AdminResult.Invalid(string.Empty, "A desk was just tagged with it. Deactivate it instead.");
        }
    }

    private AdminResult Invalid(DomainValidationException ex)
    {
        var dot = ex.Code.IndexOf('.', StringComparison.Ordinal);
        LogInvalid(ex.Code);
        return AdminResult.Invalid(dot > 0 ? ex.Code[..dot] : string.Empty, ex.Message);
    }

    private AdminResult Duplicate()
    {
        LogInvalid("Name.Duplicate");
        return AdminResult.Invalid(nameof(EquipmentTagInput.Name), NameTaken);
    }

    private AdminResult Conflict(string action, Guid id)
    {
        LogConflict(action, id);
        return AdminResult.Conflict();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Equipment tag {EquipmentTagId} {Change}")]
    private partial void LogTagChanged(Guid equipmentTagId, string change);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delete of equipment tag {EquipmentTagId} rejected: desks use it")]
    private partial void LogInUse(Guid? equipmentTagId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid? targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin input rejected: {ValidationCode}")]
    private partial void LogInvalid(string validationCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} on {EntityId} rejected: changed by someone else (stale row version)")]
    private partial void LogConflict(string adminAction, Guid entityId);
}
