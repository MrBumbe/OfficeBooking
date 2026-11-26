using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Locations;

/// <summary>A floor in a building. Its floor plan (T17b) is a separate <see cref="FloorPlan"/>.</summary>
public sealed class Floor : SoftDeletableEntity, IAudited
{
    public const int NameMaxLength = 100;

    private Floor()
    {
        Name = null!;
    }

    public Guid BuildingId { get; private set; }

    public string Name { get; private set; }

    /// <summary>Display order among siblings (ascending).</summary>
    public int SortOrder { get; private set; }

    public static Floor Create(Guid buildingId, string name, int sortOrder = 0)
    {
        var entity = new Floor { BuildingId = Guard.NotEmpty(buildingId, nameof(BuildingId)) };
        entity.Update(name, sortOrder);
        return entity;
    }

    public void Update(string name, int sortOrder)
    {
        Name = Guard.Required(name, nameof(Name), NameMaxLength);
        SortOrder = sortOrder;
    }
}
