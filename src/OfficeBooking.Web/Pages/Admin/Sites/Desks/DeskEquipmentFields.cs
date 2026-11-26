using OfficeBooking.Application.Admin.Locations;

namespace OfficeBooking.Web.Pages.Admin.Sites.Desks;

/// <summary>
/// Model of the <c>_DeskEquipmentFields</c> partial: the site's tags and the ticked ones (T17f). Inactive tags are listed
/// only when ticked or in <see cref="AlwaysShown"/> (the desk's stored tags, so unticking one in a failed post keeps it visible).
/// </summary>
public sealed record DeskEquipmentFields(Guid SiteId, IReadOnlyList<EquipmentOption> Options, IReadOnlyCollection<Guid> Selected)
{
    public IReadOnlyCollection<Guid> AlwaysShown { get; init; } = [];

    public IEnumerable<EquipmentOption> Shown =>
        Options.Where(o => o.IsActive || Selected.Contains(o.Id) || AlwaysShown.Contains(o.Id));
}
