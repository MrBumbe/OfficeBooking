namespace OfficeBooking.Application.Admin.Locations;

/// <summary>Editable site fields. <see cref="TimeZoneId"/> is an IANA id (e.g. <c>Europe/Stockholm</c>).</summary>
public sealed record SiteInput(string? Name, string? Code, string? TimeZoneId, string? Address);

/// <summary>Editable building fields.</summary>
public sealed record BuildingInput(string? Name, int SortOrder);

/// <summary>A row in the site list.</summary>
public sealed record SiteListItem(Guid Id, string Name, string Code, string TimeZoneId, bool IsActive, int BuildingCount);

/// <summary>A building on the site details page.</summary>
public sealed record BuildingListItem(Guid Id, string Name, int SortOrder, bool IsActive, int FloorCount);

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
    IReadOnlyList<BuildingListItem> Buildings);

/// <summary>A building for the edit form.</summary>
public sealed record BuildingDetails(
    Guid Id,
    Guid SiteId,
    string SiteName,
    string Name,
    int SortOrder,
    bool IsActive,
    string RowVersion);

/// <summary>Bounds for <see cref="BuildingInput.SortOrder"/> (shared with the form validation).</summary>
public static class LocationSortOrder
{
    public const int Min = 0;
    public const int Max = 9999;
}
