using Microsoft.AspNetCore.Mvc;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Floors;

/// <summary>Floor overview with its areas.</summary>
public class DetailsModel(ILocationAdminService service) : LocationChildrenPageModel
{
    public FloorDetails Floor { get; private set; } = null!;

    protected override string Noun => "Floor";

    protected override string ChildNoun => "Area";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetFloorAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Floor = result.Value!;
        return Page();
    }

    protected override Task<AdminResult> SetActiveAsync(Guid id, bool active, CancellationToken cancellationToken) =>
        service.SetFloorActiveAsync(id, active, cancellationToken);

    protected override Task<AdminResult> SetChildActiveAsync(Guid childId, bool active, CancellationToken cancellationToken) =>
        service.SetAreaActiveAsync(childId, active, cancellationToken);

    protected override Task<AdminResult> DeleteChildAsync(Guid childId, CancellationToken cancellationToken) =>
        service.DeleteAreaAsync(childId, cancellationToken);
}
