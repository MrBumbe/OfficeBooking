using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Application.Common.TimeZones;
using OfficeBooking.Domain.Common;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>Create a site. Global Admins only (policy here + role check in the service).</summary>
[Authorize(Policy = AppPolicies.RequireGlobalAdmin)]
public class CreateModel(ILocationAdminService service, ITimeZoneCatalog timeZones, IClock clock) : PageModel
{
    [BindProperty]
    public SiteForm Input { get; set; } = new();

    public void OnGet()
    {
        Input.TimeZoneId = TimeZonePicker.ServerDefault();
        LoadTimeZones();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            LoadTimeZones();
            return Page();
        }

        var result = await service.CreateSiteAsync(Input.ToInput(), cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (!result.Succeeded)
        {
            ModelState.AddErrors(result);
            LoadTimeZones();
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, $"Site \"{Input.Name?.Trim()}\" created.");
        return RedirectToPage("Details", new { id = result.Value });
    }

    private void LoadTimeZones() =>
        ViewData[TimeZonePicker.ViewDataKey] = TimeZonePicker.Options(timeZones, clock.UtcNow, Input.TimeZoneId);
}
