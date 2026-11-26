using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Admin.Locations;

/// <summary>
/// Editable site fields. <see cref="TimeZoneId"/> is an IANA id (e.g. <c>Europe/Stockholm</c>); <see cref="ShowBookedBy"/>
/// is the privacy setting (who booked a desk is visible to every user, T17); <see cref="ShowDeskLabelsOnPlan"/> shows desk
/// codes as text on floor plan markers (T17e); <see cref="PlanDeskFill"/> is how desk shapes on plans are filled (T17g).
/// </summary>
public sealed record SiteInput(
    string? Name,
    string? Code,
    string? TimeZoneId,
    string? Address,
    bool ShowBookedBy = true,
    bool ShowDeskLabelsOnPlan = false,
    PlanDeskFill PlanDeskFill = PlanDeskFill.Translucent);

/// <summary>Editable fields of a building, floor or area (name unique among its siblings).</summary>
public sealed record LocationNameInput(string? Name, int SortOrder);

/// <summary>
/// Editable desk fields. <see cref="AreaId"/> must be an area on the desk's own site. <see cref="Note"/>: plain-text note
/// for the booking dialog (empty = none). <see cref="EquipmentTagIds"/>: the desk's equipment tags (T17f) – tags of the
/// desk's site; a tag not yet on the desk must be active. <c>null</c> leaves the desk's tags unchanged.
/// </summary>
public sealed record DeskInput(
    string? Code, string? Name, Guid AreaId, bool IsBookable, string? Note = null, IReadOnlyList<Guid>? EquipmentTagIds = null);

/// <summary>Bulk-add desks: <see cref="Range"/> like <c>A01-A20</c> (see <see cref="DeskCodeRange"/>).</summary>
public sealed record DeskBulkInput(string? Range, bool IsBookable);

/// <summary>A row in the site list.</summary>
public sealed record SiteListItem(Guid Id, string Name, string Code, string TimeZoneId, bool IsActive, int BuildingCount);

/// <summary>A building on the site details page. <see cref="CanDelete"/>: no floors (ADR-011).</summary>
public sealed record BuildingListItem(Guid Id, string Name, int SortOrder, bool IsActive, int FloorCount, bool CanDelete);

/// <summary>A floor on the building page. <see cref="CanDelete"/>: no areas.</summary>
public sealed record FloorListItem(Guid Id, string Name, int SortOrder, bool IsActive, int AreaCount, int DeskCount, bool CanDelete);

/// <summary>An area on the floor page. <see cref="CanDelete"/>: no desks.</summary>
public sealed record AreaListItem(Guid Id, string Name, int SortOrder, bool IsActive, int DeskCount, bool CanDelete);

/// <summary>A desk on the area page. <see cref="CanDelete"/>: never booked (bookings are never deleted).</summary>
public sealed record DeskListItem(Guid Id, string Code, string? Name, bool IsActive, bool IsBookable, bool CanDelete)
{
    /// <summary>Names of the desk's active equipment tags (T17f), in display order.</summary>
    public IReadOnlyList<string> Equipment { get; init; } = [];
}

/// <summary>
/// Ancestors of a location (breadcrumbs): the site, then – as far as they apply – building, floor and area.
/// <see cref="InactiveAncestor"/> names the highest deactivated ancestor (nothing below it can be booked), or <c>null</c>.
/// </summary>
public sealed record LocationPath(
    Guid SiteId,
    string SiteName,
    Guid? BuildingId = null,
    string? BuildingName = null,
    Guid? FloorId = null,
    string? FloorName = null,
    Guid? AreaId = null,
    string? AreaName = null,
    string? InactiveAncestor = null);

/// <summary>Site with its buildings. <see cref="RowVersion"/> is the opaque concurrency token for the edit form.</summary>
public sealed record SiteDetails(
    Guid Id,
    string Name,
    string Code,
    string TimeZoneId,
    string? Address,
    bool IsActive,
    DateTimeOffset? DeactivatedAt,
    string RowVersion,
    IReadOnlyList<BuildingListItem> Buildings,
    bool ShowBookedBy = true,
    bool ShowDeskLabelsOnPlan = false,
    PlanDeskFill PlanDeskFill = PlanDeskFill.Translucent);

/// <summary>A building with its floors.</summary>
public sealed record BuildingDetails(
    Guid Id,
    Guid SiteId,
    string SiteName,
    string Name,
    int SortOrder,
    bool IsActive,
    string RowVersion,
    LocationPath Path,
    IReadOnlyList<FloorListItem> Floors);

/// <summary>A floor with its areas. <see cref="Path"/> = site + building.</summary>
public sealed record FloorDetails(
    Guid Id,
    LocationPath Path,
    string Name,
    int SortOrder,
    bool IsActive,
    string RowVersion,
    IReadOnlyList<AreaListItem> Areas);

/// <summary>An area with its desks. <see cref="Path"/> = site + building + floor.</summary>
public sealed record AreaDetails(
    Guid Id,
    LocationPath Path,
    string Name,
    int SortOrder,
    bool IsActive,
    string RowVersion,
    IReadOnlyList<DeskListItem> Desks);

/// <summary>A desk for the edit form. <see cref="Path"/> = site + building + floor + area.</summary>
public sealed record DeskDetails(
    Guid Id,
    LocationPath Path,
    string Code,
    string? Name,
    bool IsBookable,
    bool IsActive,
    string RowVersion,
    string? Note = null)
{
    /// <summary>Ids of the desk's equipment tags (active and inactive).</summary>
    public IReadOnlyList<Guid> EquipmentTagIds { get; init; } = [];
}

/// <summary>An area a desk can be placed in (desk edit form), labelled "Building / Floor / Area".</summary>
public sealed record AreaOption(Guid Id, string Label, bool IsActive);

/// <summary>Bounds for <see cref="LocationNameInput.SortOrder"/> (shared with the form validation).</summary>
public static class LocationSortOrder
{
    public const int Min = 0;
    public const int Max = 9999;
}
