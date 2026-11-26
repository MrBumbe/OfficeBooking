using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>
/// Site overview with its buildings; deactivate/reactivate the site, deactivate/reactivate/delete a building (scope
/// checked by the service). Site Managers see the page without the site-level actions (edit, policy, access, deactivate).
/// </summary>
public class DetailsModel(ILocationAdminService service, IAccessScope scope) : PageModel
{
    public SiteDetails Site { get; private set; } = null!;

    /// <summary>Site Admin of this site or Global Admin (not Site Manager).</summary>
    public bool CanAdministerSite { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetSiteAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Site = result.Value!;
        CanAdministerSite = scope.CanAdministerSite(Site.Id);
        return Page();
    }

    public Task<IActionResult> OnPostDeactivateAsync(Guid id, CancellationToken cancellationToken) =>
        Apply(id, service.SetSiteActiveAsync(id, active: false, cancellationToken), "Site deactivated. It can no longer be booked.");

    public Task<IActionResult> OnPostReactivateAsync(Guid id, CancellationToken cancellationToken) =>
        Apply(id, service.SetSiteActiveAsync(id, active: true, cancellationToken), "Site reactivated.");

    public Task<IActionResult> OnPostDeactivateBuildingAsync(Guid id, Guid buildingId, CancellationToken cancellationToken) =>
        ApplyToBuilding(id, buildingId, active: false, "Building deactivated.", cancellationToken);

    public Task<IActionResult> OnPostReactivateBuildingAsync(Guid id, Guid buildingId, CancellationToken cancellationToken) =>
        ApplyToBuilding(id, buildingId, active: true, "Building reactivated.", cancellationToken);

    public async Task<IActionResult> OnPostDeleteBuildingAsync(Guid id, Guid buildingId, CancellationToken cancellationToken)
    {
        var building = await service.GetBuildingAsync(buildingId, cancellationToken);
        if (this.ToHttpFailure(building) is { } failure)
        {
            return failure;
        }

        if (building.Value!.SiteId != id)
        {
            return NotFound();
        }

        return await Apply(id, service.DeleteBuildingAsync(buildingId, cancellationToken), "Building deleted.");
    }

    private async Task<IActionResult> ApplyToBuilding(Guid id, Guid buildingId, bool active, string message, CancellationToken cancellationToken)
    {
        // The building's own site (from the DB) is authorized by the service; the route's site id only picks the page
        // to return to, so a building of another site is rejected as not found here.
        var building = await service.GetBuildingAsync(buildingId, cancellationToken);
        if (this.ToHttpFailure(building) is { } failure)
        {
            return failure;
        }

        if (building.Value!.SiteId != id)
        {
            return NotFound();
        }

        return await Apply(id, service.SetBuildingActiveAsync(buildingId, active, cancellationToken), message);
    }

    private async Task<IActionResult> Apply(Guid id, Task<AdminResult> operation, string message)
    {
        var result = await operation;
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (result.Succeeded)
        {
            TempData.AddStatusMessage(StatusLevel.Success, message);
        }
        else
        {
            TempData.AddStatusMessage(
                StatusLevel.Danger,
                result.Outcome == AdminOutcome.Conflict ? AdminResults.ConflictMessage : string.Join(" ", result.Errors.Values));
        }

        return RedirectToPage("Details", new { id });
    }
}
