using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Buildings;

/// <summary>Add a building to a site (Global Admin, or Site Admin of that site).</summary>
public class CreateModel(ILocationAdminService service) : PageModel
{
    [BindProperty]
    public LocationNameForm Input { get; set; } = new();

    private SiteDetails? _site;

    public Guid SiteId { get; private set; }

    public string SiteName { get; private set; } = string.Empty;

    public async Task<IActionResult> OnGetAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var failure = await LoadSiteAsync(siteId, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        // Suggest placing the new building last.
        var buildings = _site!.Buildings;
        Input.SortOrder = buildings.Count == 0 ? 0 : Math.Min(LocationSortOrder.Max, buildings.Max(b => b.SortOrder) + 10);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var failure = await LoadSiteAsync(siteId, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await service.CreateBuildingAsync(siteId, Input.ToInput(), cancellationToken);
        if (this.ToHttpFailure(result) is { } createFailure)
        {
            return createFailure;
        }

        if (!result.Succeeded)
        {
            ModelState.AddErrors(result);
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, $"Building \"{Input.Name?.Trim()}\" added.");
        return RedirectToPage("/Admin/Sites/Details", new { id = siteId });
    }

    private async Task<IActionResult?> LoadSiteAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var site = await service.GetSiteAsync(siteId, cancellationToken);
        if (this.ToHttpFailure(site) is { } failure)
        {
            return failure;
        }

        _site = site.Value!;
        SiteId = siteId;
        SiteName = _site.Name;
        return null;
    }
}
