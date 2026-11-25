using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Desks;

/// <summary>Add a range of desks (e.g. A01–A20) to an area in one go – all or nothing.</summary>
public class BulkModel(ILocationAdminService service) : PageModel
{
    [BindProperty]
    public DeskBulkForm Input { get; set; } = new();

    public LocationPath Path { get; private set; } = null!;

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

        var result = await service.CreateDesksAsync(areaId, Input.ToInput(), cancellationToken);
        if (this.ToHttpFailure(result) is { } createFailure)
        {
            return createFailure;
        }

        if (!result.Succeeded)
        {
            ModelState.AddErrors(result);
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, $"{result.Value} desks added.");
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
        return null;
    }
}
