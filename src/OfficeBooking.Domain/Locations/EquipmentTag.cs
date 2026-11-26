using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Locations;

/// <summary>
/// An equipment tag of a site (T17f), e.g. "Dual monitors" or "Height-adjustable". Each site manages its own list (no
/// hardcoded tags); desks are tagged through <see cref="DeskEquipment"/>. A tag that was never used can be deleted,
/// a used one is deactivated (it disappears from the booking dialog and the desk form, the assignments are kept).
/// </summary>
public sealed class EquipmentTag : SoftDeletableEntity, IAudited
{
    public const int NameMaxLength = 50;

    private EquipmentTag()
    {
        Name = null!;
    }

    public Guid SiteId { get; private set; }

    /// <summary>Unique per site (case-insensitive, checked by the application layer + unique index).</summary>
    public string Name { get; private set; }

    /// <summary>Display order (ascending, then by name).</summary>
    public int SortOrder { get; private set; }

    public static EquipmentTag Create(Guid siteId, string name, int sortOrder = 0)
    {
        var tag = new EquipmentTag { SiteId = Guard.NotEmpty(siteId, nameof(SiteId)) };
        tag.Update(name, sortOrder);
        return tag;
    }

    public void Update(string name, int sortOrder)
    {
        Name = Guard.Required(name, nameof(Name), NameMaxLength);
        SortOrder = sortOrder;
    }
}

/// <summary>
/// A desk has an equipment tag (T17f). The tag must belong to the desk's site (checked by the application layer).
/// Removed (hard delete, audited) when the tag is unticked on the desk.
/// </summary>
public sealed class DeskEquipment : Entity, IAudited
{
    private DeskEquipment()
    {
    }

    public Guid DeskId { get; private set; }

    public Guid EquipmentTagId { get; private set; }

    public static DeskEquipment Create(Guid deskId, Guid equipmentTagId) => new()
    {
        DeskId = Guard.NotEmpty(deskId, nameof(DeskId)),
        EquipmentTagId = Guard.NotEmpty(equipmentTagId, nameof(EquipmentTagId)),
    };
}
