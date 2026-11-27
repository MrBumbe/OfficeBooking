using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Admin.Locations;

/// <summary>A point on a floor plan (fractions 0–1 of the image width/height).</summary>
public sealed record PlanPoint(double X, double Y);

/// <summary>
/// Where a desk is on a floor plan: its centre (fractions of the image width/height) and optionally its shape (T17g) –
/// <see cref="Width"/>/<see cref="Height"/> as fractions of the image <b>width</b>, <see cref="Rotation"/> in degrees
/// clockwise. Without a shape the desk is a dot/label marker.
/// </summary>
public sealed record PlanDeskPlacement(double X, double Y, double? Width = null, double? Height = null, double Rotation = 0)
{
    public bool HasShape => Width is not null && Height is not null;
}

/// <summary>A rectangle on a floor plan: top-left corner and size, fractions 0–1 of the image.</summary>
public sealed record PlanRect(double X, double Y, double Width, double Height);

/// <summary>Metadata of a floor's plan image. <see cref="ImageVersion"/> changes whenever the image does (URL cache key).</summary>
public sealed record FloorPlanInfo(
    Guid Id,
    string ContentType,
    int Width,
    int Height,
    int SizeBytes,
    string Sha256,
    string? FileName,
    DateTimeOffset UpdatedAt,
    string RowVersion)
{
    public string ImageVersion => Sha256[..16];
}

/// <summary>Everything the floor plan editor needs: the floor, its plan (if any), its desks and areas with their placement.</summary>
public sealed record FloorPlanEditor(
    Guid FloorId,
    LocationPath Path,
    string FloorName,
    bool FloorIsActive,
    FloorPlanInfo? Plan,
    IReadOnlyList<PlanDeskItem> Desks,
    IReadOnlyList<PlanAreaItem> Areas,
    PlanDeskFill DeskFill = PlanDeskFill.Translucent)
{
    /// <summary>Every desk code already used on the floor's site (codes are unique per site) – for code suggestions (T17h).</summary>
    public IReadOnlyList<string> SiteDeskCodes { get; init; } = [];

    public int PlacedDeskCount => Desks.Count(d => d.Position is not null);
}

/// <summary>
/// A desk of the floor in the editor; <see cref="Position"/> is <c>null</c> when it is not on the plan yet.
/// <see cref="HasBookings"/>: the desk was ever booked, so it can only be deactivated, not deleted (T17h).
/// <see cref="IsDeskActive"/> is the desk's own flag (<see cref="IsActive"/> also includes its area).
/// </summary>
public sealed record PlanDeskItem(
    Guid Id,
    string Code,
    string? Name,
    Guid AreaId,
    string AreaName,
    bool IsActive,
    bool IsBookable,
    PlanDeskPlacement? Position,
    bool HasBookings = false,
    bool IsDeskActive = true);

/// <summary>An area of the floor in the editor; <see cref="Shape"/> is <c>null</c> when it is not marked on the plan.</summary>
public sealed record PlanAreaItem(Guid Id, string Name, bool IsActive, PlanRect? Shape);

/// <summary>An uploaded image file (bytes as received; the type is detected from the content).</summary>
public sealed record FloorPlanUpload(byte[] Data, string? FileName);

/// <summary>
/// The complete layout of a plan as saved by the editor: desks and areas not listed are taken off the plan.
/// Desk changes made in the editor (T17h, ADR-043) are saved in the same transaction: <see cref="NewDesks"/> are created
/// and placed, <see cref="DeleteDeskIds"/> (never booked) are deleted, <see cref="DeactivateDeskIds"/> are deactivated.
/// Area changes (T17i, ADR-045) too: <see cref="NewAreas"/> are created – their <see cref="NewAreaInput.Key"/> stands for
/// the area's id in <see cref="Areas"/> and <see cref="NewDesks"/> – and <see cref="RenameAreas"/> renames areas of the floor.
/// </summary>
public sealed record FloorPlanLayoutInput(IReadOnlyList<DeskPlacementInput> Desks, IReadOnlyList<AreaShapeInput> Areas)
{
    /// <summary>Upper bound for each list (a floor never has more desks than this in practice).</summary>
    public const int MaxItems = 5000;

    /// <summary>Upper bound for desks created by one save.</summary>
    public const int MaxNewDesks = 500;

    /// <summary>Upper bound for areas created or renamed by one save.</summary>
    public const int MaxAreaChanges = 100;

    public IReadOnlyList<NewDeskInput> NewDesks { get; init; } = [];

    public IReadOnlyList<Guid> DeleteDeskIds { get; init; } = [];

    public IReadOnlyList<Guid> DeactivateDeskIds { get; init; } = [];

    public IReadOnlyList<NewAreaInput> NewAreas { get; init; } = [];

    public IReadOnlyList<AreaRenameInput> RenameAreas { get; init; } = [];
}

/// <summary>
/// An area created in the floor plan editor (T17i): <see cref="Key"/> is a temporary id chosen by the editor, used in the
/// same layout for the area's rectangle and its new desks; the area gets its own id when it is created.
/// </summary>
public sealed record NewAreaInput(Guid Key, string? Name);

/// <summary>A new name for an area of the floor, given in the floor plan editor (T17i).</summary>
public sealed record AreaRenameInput(Guid AreaId, string? Name);

/// <summary>A desk created in the floor plan editor (T17h): its area (on this floor), code and place on the plan.</summary>
public sealed record NewDeskInput(Guid AreaId, string? Code, double X, double Y, double? Width = null, double? Height = null, double Rotation = 0);

/// <summary>A desk on the plan; <see cref="Width"/>/<see cref="Height"/> both <c>null</c> = dot marker (T17g).</summary>
public sealed record DeskPlacementInput(Guid DeskId, double X, double Y, double? Width = null, double? Height = null, double Rotation = 0);

public sealed record AreaShapeInput(Guid AreaId, double X, double Y, double Width, double Height);

/// <summary>Result of a layout save: how many desks and areas are now on the plan, and the desk changes made (T17h).</summary>
public sealed record FloorPlanLayoutSaved(int DeskCount, int AreaCount, int CreatedDesks = 0, int DeletedDesks = 0, int DeactivatedDesks = 0)
{
    /// <summary>Areas created by the save (T17i).</summary>
    public int CreatedAreas { get; init; }

    /// <summary>Areas renamed by the save (T17i).</summary>
    public int RenamedAreas { get; init; }
}
