using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Floors;

/// <summary>Add a floor to a building (scope checked by the service against the building's site).</summary>
public class CreateModel(ILocationAdminService service) : PageModel
{
    [BindProperty]
    public LocationNameForm Input { get; set; } = new();

    public LocationPath Path { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid buildingId, CancellationToken cancellationToken)
    {
        var building = await service.GetBuildingAsync(buildingId, cancellationToken);
        if (this.ToHttpFailure(building) is { } failure)
        {
            return failure;
        }

        Load(building.Value!);
        var floors = building.Value!.Floors;
        Input.SortOrder = floors.Count == 0 ? 0 : Math.Min(LocationSortOrder.Max, floors.Max(f => f.SortOrder) + 10);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid buildingId, CancellationToken cancellationToken)
    {
        var building = await service.GetBuildingAsync(buildingId, cancellationToken);
        if (this.ToHttpFailure(building) is { } failure)
        {
            return failure;
        }

        Load(building.Value!);
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await service.CreateFloorAsync(buildingId, Input.ToInput(), cancellationToken);
        if (this.ToHttpFailure(result) is { } createFailure)
        {
            return createFailure;
        }

        if (!result.Succeeded)
        {
            ModelState.AddErrors(result);
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, $"Floor \"{Input.Name?.Trim()}\" added.");
        return RedirectToPage("/Admin/Sites/Floors/Details", new { id = result.Value });
    }

    private void Load(BuildingDetails building) =>
        Path = building.Path.WithBuilding(building.Id, building.Name, building.IsActive);
}
