using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Policies;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Policies;

/// <summary>Edit the global default booking policy. Global Admins only (policy here + role check in the service).</summary>
[Authorize(Policy = AppPolicies.RequireGlobalAdmin)]
public class GlobalModel(IPolicyAdminService service) : PageModel
{
    [BindProperty]
    public PolicyForm Input { get; set; } = new();

    /// <summary>Row version the form was rendered from ("" when no global row exists yet).</summary>
    [BindProperty]
    public string? RowVersion { get; set; }

    public GlobalPolicyDetails Details { get; private set; } = null!;

    public bool IsConflict { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var result = await service.GetGlobalPolicyAsync(cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Details = result.Value!;
        RowVersion = Details.RowVersion;
        Input = PolicyForm.From(Details.Settings);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var current = await service.GetGlobalPolicyAsync(cancellationToken);
        if (this.ToHttpFailure(current) is { } failure)
        {
            return failure;
        }

        Details = current.Value!;
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await service.SaveGlobalPolicyAsync(Input.ToInput(), RowVersion, cancellationToken);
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

        TempData.AddStatusMessage(StatusLevel.Success, "Global default policy saved.");
        return RedirectToPage("Index");
    }
}
