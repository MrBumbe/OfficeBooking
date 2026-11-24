using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Locations;

/// <summary>An area (zone/neighbourhood) on a floor that groups desks.</summary>
public sealed class Area : SoftDeletableEntity, IAudited
{
    public const int NameMaxLength = 100;

    private Area()
    {
        Name = null!;
    }

    public Guid FloorId { get; private set; }

    public string Name { get; private set; }

    /// <summary>Display order among siblings (ascending).</summary>
    public int SortOrder { get; private set; }

    public static Area Create(Guid floorId, string name, int sortOrder = 0)
    {
        var entity = new Area { FloorId = Guard.NotEmpty(floorId, nameof(FloorId)) };
        entity.Update(name, sortOrder);
        return entity;
    }

    public void Update(string name, int sortOrder)
    {
        Name = Guard.Required(name, nameof(Name), NameMaxLength);
        SortOrder = sortOrder;
    }
}
