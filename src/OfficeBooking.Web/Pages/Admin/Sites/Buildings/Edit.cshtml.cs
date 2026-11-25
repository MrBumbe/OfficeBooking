using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Buildings;

/// <summary>Edit a building. Authorized against the building's site as stored in the database.</summary>
public class EditModel(ILocationAdminService service) : PageModel
{
    [BindProperty]
    public LocationNameForm Input { get; set; } = new();

    [BindProperty]
    public string? RowVersion { get; set; }

    public Guid Id { get; private set; }

    public Guid SiteId { get; private set; }

    public string SiteName { get; private set; } = string.Empty;

    public string BuildingName { get; private set; } = string.Empty;

    public bool IsConflict { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var failure = await LoadAsync(id, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken cancellationToken)
    {
        var posted = Input;
        var postedVersion = RowVersion;
        var failure = await LoadAsync(id, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        Input = posted;
        RowVersion = postedVersion;
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await service.UpdateBuildingAsync(id, Input.ToInput(), RowVersion, cancellationToken);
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

        TempData.AddStatusMessage(StatusLevel.Success, "Building saved.");
        return RedirectToPage("/Admin/Sites/Buildings/Details", new { id });
    }

    /// <summary>Loads the stored building (authorizing the request) and fills the form from it.</summary>
    private async Task<IActionResult?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetBuildingAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        var building = result.Value!;
        Id = building.Id;
        SiteId = building.SiteId;
        SiteName = building.SiteName;
        BuildingName = building.Name;
        RowVersion = building.RowVersion;
        Input = new LocationNameForm { Name = building.Name, SortOrder = building.SortOrder };
        return null;
    }
}
