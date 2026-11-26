using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Desks;

/// <summary>Add one desk to an area (scope checked by the service against the area's site).</summary>
public class CreateModel(ILocationAdminService service, IEquipmentAdminService equipment) : PageModel
{
    [BindProperty]
    public DeskForm Input { get; set; } = new();

    public LocationPath Path { get; private set; } = null!;

    public DeskEquipmentFields Equipment { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid areaId, CancellationToken cancellationToken) =>
        await LoadAsync(areaId, cancellationToken) ?? Page();

    public async Task<IActionResult> OnPostAsync(Guid areaId, CancellationToken cancellationToken)
    {
        if (await LoadAsync(areaId, cancellationToken) is { } failure)
        {
            return failure;
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        // The area comes from the route; a posted AreaId is ignored.
        Input.AreaId = areaId;
        var result = await service.CreateDeskAsync(Input.ToInput(), cancellationToken);
        if (this.ToHttpFailure(result) is { } createFailure)
        {
            return createFailure;
        }

        if (!result.Succeeded)
        {
            ModelState.AddErrors(result);
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, $"Desk {Input.Code?.Trim().ToUpperInvariant()} added.");
        return RedirectToPage("/Admin/Sites/Areas/Details", new { id = areaId });
    }

    private async Task<IActionResult?> LoadAsync(Guid areaId, CancellationToken cancellationToken)
    {
        var area = await service.GetAreaAsync(areaId, cancellationToken);
        if (this.ToHttpFailure(area) is { } failure)
        {
            return failure;
        }

        var value = area.Value!;
        Path = value.Path.WithArea(value.Id, value.Name, value.IsActive);
        var options = await equipment.ListOptionsAsync(Path.SiteId, cancellationToken);
        Equipment = new DeskEquipmentFields(Path.SiteId, options.Value ?? [], Input.EquipmentTagIds);
        return null;
    }
}
