using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Policies;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Policies;

/// <summary>
/// A site's booking policy: effective settings + preview, create/edit the site's own policy, or remove it to fall back
/// to the global default. Global Admin, or Site Admin of this site (checked by the service against the DB row).
/// </summary>
public class SiteModel(IPolicyAdminService service) : PageModel
{
    [BindProperty]
    public PolicyForm Input { get; set; } = new();

    /// <summary>Row version of the site's own policy the form was rendered from ("" = the site had none).</summary>
    [BindProperty]
    public string? RowVersion { get; set; }

    public SitePolicyDetails Details { get; private set; } = null!;

    public bool IsConflict { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var result = await service.GetSitePolicyAsync(siteId, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Details = result.Value!;
        RowVersion = Details.RowVersion;
        Input = PolicyForm.From(Details.Settings);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid siteId, CancellationToken cancellationToken)
    {
        // Loaded first: also authorizes the request before any input is processed.
        var current = await service.GetSitePolicyAsync(siteId, cancellationToken);
        if (this.ToHttpFailure(current) is { } failure)
        {
            return failure;
        }

        Details = current.Value!;
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await service.SaveSitePolicyAsync(siteId, Input.ToInput(), RowVersion, cancellationToken);
        if (this.ToHttpFailure(result) is { } saveFailure)
        {
            return saveFailure;
        }

        if (!result.Succeeded)
        {
            IsConflict = result.Outcome == AdminOutcome.Conflict;
            ModelState.AddErrors(result);
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, $"Booking policy for {Details.SiteName} saved.");
        return RedirectToPage("Site", new { siteId });
    }

    public async Task<IActionResult> OnPostRemoveAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var result = await service.RemoveSitePolicyAsync(siteId, RowVersion, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (result.Outcome == AdminOutcome.Conflict)
        {
            TempData.AddStatusMessage(StatusLevel.Warning, AdminResults.ConflictMessage);
        }
        else
        {
            TempData.AddStatusMessage(StatusLevel.Success, "Site policy removed – the global default applies again.");
        }

        return RedirectToPage("Site", new { siteId });
    }
}
