using Microsoft.AspNetCore.Mvc;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Buildings;

/// <summary>Building overview with its floors.</summary>
public class DetailsModel(ILocationAdminService service) : LocationChildrenPageModel
{
    public BuildingDetails Building { get; private set; } = null!;

    protected override string Noun => "Building";

    protected override string ChildNoun => "Floor";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetBuildingAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Building = result.Value!;
        return Page();
    }

    protected override Task<AdminResult> SetActiveAsync(Guid id, bool active, CancellationToken cancellationToken) =>
        service.SetBuildingActiveAsync(id, active, cancellationToken);

    protected override Task<AdminResult> SetChildActiveAsync(Guid childId, bool active, CancellationToken cancellationToken) =>
        service.SetFloorActiveAsync(childId, active, cancellationToken);

    protected override Task<AdminResult> DeleteChildAsync(Guid childId, CancellationToken cancellationToken) =>
        service.DeleteFloorAsync(childId, cancellationToken);
}
