using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Locations;

/// <summary>A bookable resource (desk; meeting room later) in an area.</summary>
public sealed class Desk : SoftDeletableEntity, IAudited
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 100;
    public const int ExternalIdMaxLength = 100;
    public const int QrTokenMaxLength = 64;
    public const int MaxCapacity = 500;
    public const int NoteMaxLength = 500;

    private Desk()
    {
        Code = null!;
    }

    /// <summary>
    /// Owning site, denormalized from the area hierarchy so that <see cref="Code"/> can be unique per site
    /// (DB unique index). Set once at creation; the application layer must pass the site of the area.
    /// </summary>
    public Guid SiteId { get; private set; }

    public Guid AreaId { get; private set; }

    /// <summary>Short code, unique per site, stored upper case (e.g. <c>A12</c>).</summary>
    public string Code { get; private set; }

    /// <summary>Optional friendly name; the UI falls back to <see cref="Code"/>.</summary>
    public string? Name { get; private set; }

    public ResourceType ResourceType { get; private set; }

    /// <summary>Number of people the resource holds (1 for desks).</summary>
    public int Capacity { get; private set; } = 1;

    /// <summary>Admin switch to temporarily block new bookings without deactivating the desk.</summary>
    public bool IsBookable { get; private set; } = true;

    /// <summary>Token for future QR check-in.</summary>
    public string? QrToken { get; private set; }

    public string? ExternalId { get; private set; }

    /// <summary>
    /// Optional plain-text note shown in the booking dialog (T17f), e.g. "Near the window, no docking station on Fridays".
    /// Line breaks are kept; never rendered as HTML.
    /// </summary>
    public string? Note { get; private set; }

    /// <summary>True when new bookings may be made for this desk.</summary>
    public bool CanBeBooked => IsActive && IsBookable;

    public static Desk Create(
        Guid siteId,
        Guid areaId,
        string code,
        string? name = null,
        ResourceType resourceType = ResourceType.Desk,
        int capacity = 1,
        string? externalId = null)
    {
        var desk = new Desk
        {
            SiteId = Guard.NotEmpty(siteId, nameof(SiteId)),
            ExternalId = Guard.Optional(externalId, nameof(ExternalId), ExternalIdMaxLength),
        };
        desk.Update(areaId, code, name, resourceType, capacity);
        return desk;
    }

    /// <summary>Updates the desk. <paramref name="areaId"/> must belong to the same site (checked by the application layer).</summary>
    public void Update(Guid areaId, string code, string? name, ResourceType resourceType, int capacity)
    {
        if (!Enum.IsDefined(resourceType))
        {
            throw new DomainValidationException("ResourceType.Invalid", "Unknown resource type.");
        }

        AreaId = Guard.NotEmpty(areaId, nameof(AreaId));
        Code = LocationCode.Normalize(code, nameof(Code), CodeMaxLength);
        Name = Guard.Optional(name, nameof(Name), NameMaxLength);
        ResourceType = resourceType;
        Capacity = Guard.Range(capacity, nameof(Capacity), 1, MaxCapacity);
    }

    public void SetBookable(bool isBookable) => IsBookable = isBookable;

    /// <summary>Sets the note (trimmed; empty = none). Windows line breaks are normalized to <c>\n</c>.</summary>
    public void SetNote(string? note) =>
        Note = Guard.Optional(note?.Replace("\r\n", "\n", StringComparison.Ordinal), nameof(Note), NoteMaxLength);

    public void SetQrToken(string? token) => QrToken = Guard.Optional(token, nameof(QrToken), QrTokenMaxLength);
}
