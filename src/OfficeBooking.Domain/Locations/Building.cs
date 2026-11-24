using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Locations;

/// <summary>A building on a site.</summary>
public sealed class Building : SoftDeletableEntity, IAudited
{
    public const int NameMaxLength = 100;

    private Building()
    {
        Name = null!;
    }

    public Guid SiteId { get; private set; }

    public string Name { get; private set; }

    /// <summary>Display order among siblings (ascending).</summary>
    public int SortOrder { get; private set; }

    public static Building Create(Guid siteId, string name, int sortOrder = 0)
    {
        var entity = new Building { SiteId = Guard.NotEmpty(siteId, nameof(SiteId)) };
        entity.Update(name, sortOrder);
        return entity;
    }

    public void Update(string name, int sortOrder)
    {
        Name = Guard.Required(name, nameof(Name), NameMaxLength);
        SortOrder = sortOrder;
    }
}
