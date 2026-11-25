using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Areas;

/// <summary>Add an area to a floor (scope checked by the service against the floor's site).</summary>
public class CreateModel(ILocationAdminService service) : PageModel
{
    [BindProperty]
    public LocationNameForm Input { get; set; } = new();

    public LocationPath Path { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid floorId, CancellationToken cancellationToken)
    {
        var floor = await service.GetFloorAsync(floorId, cancellationToken);
        if (this.ToHttpFailure(floor) is { } failure)
        {
            return failure;
        }

        Load(floor.Value!);
        var areas = floor.Value!.Areas;
        Input.SortOrder = areas.Count == 0 ? 0 : Math.Min(LocationSortOrder.Max, areas.Max(a => a.SortOrder) + 10);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid floorId, CancellationToken cancellationToken)
    {
        var floor = await service.GetFloorAsync(floorId, cancellationToken);
        if (this.ToHttpFailure(floor) is { } failure)
        {
            return failure;
        }

        Load(floor.Value!);
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await service.CreateAreaAsync(floorId, Input.ToInput(), cancellationToken);
        if (this.ToHttpFailure(result) is { } createFailure)
        {
            return createFailure;
        }

        if (!result.Succeeded)
        {
            ModelState.AddErrors(result);
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, $"Area \"{Input.Name?.Trim()}\" added.");
        return RedirectToPage("/Admin/Sites/Areas/Details", new { id = result.Value });
    }

    private void Load(FloorDetails floor) =>
        Path = floor.Path.WithFloor(floor.Id, floor.Name, floor.IsActive);
}
