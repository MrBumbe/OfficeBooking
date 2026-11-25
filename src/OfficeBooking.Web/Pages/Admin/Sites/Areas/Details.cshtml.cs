using Microsoft.AspNetCore.Mvc;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Areas;

/// <summary>Area overview with its desks: add (single/bulk), block/allow bookings, deactivate, delete.</summary>
public class DetailsModel(ILocationAdminService service) : LocationChildrenPageModel
{
    public AreaDetails Area { get; private set; } = null!;

    protected override string Noun => "Area";

    protected override string ChildNoun => "Desk";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetAreaAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Area = result.Value!;
        return Page();
    }

    public async Task<IActionResult> OnPostSetBookableAsync(Guid id, Guid childId, bool bookable, CancellationToken cancellationToken) =>
        Done(id, await service.SetDeskBookableAsync(childId, bookable, cancellationToken),
            bookable ? "Desk can be booked again." : "Desk blocked for new bookings. Existing bookings are kept.");

    protected override Task<AdminResult> SetActiveAsync(Guid id, bool active, CancellationToken cancellationToken) =>
        service.SetAreaActiveAsync(id, active, cancellationToken);

    protected override Task<AdminResult> SetChildActiveAsync(Guid childId, bool active, CancellationToken cancellationToken) =>
        service.SetDeskActiveAsync(childId, active, cancellationToken);

    protected override Task<AdminResult> DeleteChildAsync(Guid childId, CancellationToken cancellationToken) =>
        service.DeleteDeskAsync(childId, cancellationToken);
}
