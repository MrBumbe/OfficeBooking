using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Floors;

/// <summary>Edit a floor. Authorized against the floor's site as stored in the database.</summary>
public class EditModel(ILocationAdminService service) : PageModel
{
    [BindProperty]
    public LocationNameForm Input { get; set; } = new();

    [BindProperty]
    public string? RowVersion { get; set; }

    public Guid Id { get; private set; }

    public LocationPath Path { get; private set; } = null!;

    public string FloorName { get; private set; } = string.Empty;

    public bool IsConflict { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken) =>
        await LoadAsync(id, cancellationToken) ?? Page();

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken cancellationToken)
    {
        var (posted, postedVersion) = (Input, RowVersion);
        if (await LoadAsync(id, cancellationToken) is { } failure)
        {
            return failure;
        }

        (Input, RowVersion) = (posted, postedVersion);
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await service.UpdateFloorAsync(id, Input.ToInput(), RowVersion, cancellationToken);
        if (this.ToHttpFailure(result) is { } updateFailure)
        {
            return updateFailure;
        }

        if (!result.Succeeded)
        {
            IsConflict = result.Outcome == AdminOutcome.Conflict;
            ModelState.AddErrors(result);
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, "Floor saved.");
        return RedirectToPage("/Admin/Sites/Floors/Details", new { id });
    }

    private async Task<IActionResult?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetFloorAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        var floor = result.Value!;
        Id = floor.Id;
        FloorName = floor.Name;
        Path = floor.Path.WithFloor(floor.Id, floor.Name, floor.IsActive);
        RowVersion = floor.RowVersion;
        Input = new LocationNameForm { Name = floor.Name, SortOrder = floor.SortOrder };
        return null;
    }
}
