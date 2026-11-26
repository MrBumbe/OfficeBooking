using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Common.TimeZones;
using OfficeBooking.Domain.Common;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>
/// Edit a site (Global Admin, or Site Admin of this site – checked by the service against the DB row). Site Managers may
/// view the site but not edit it (ADR-032), so the form is refused for them as well.
/// </summary>
public class EditModel(ILocationAdminService service, ITimeZoneCatalog timeZones, IClock clock, IAccessScope scope) : PageModel
{
    [BindProperty]
    public SiteForm Input { get; set; } = new();

    /// <summary>Row version the form was rendered from (optimistic concurrency).</summary>
    [BindProperty]
    public string? RowVersion { get; set; }

    public Guid Id { get; private set; }

    /// <summary>Name as stored (for the heading/breadcrumb while the form holds unsaved input).</summary>
    public string SiteName { get; private set; } = string.Empty;

    public bool IsConflict { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetSiteAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (!scope.CanAdministerSite(id))
        {
            return Forbid();
        }

        var site = result.Value!;
        Id = site.Id;
        SiteName = site.Name;
        RowVersion = site.RowVersion;
        Input = new SiteForm { Name = site.Name, Code = site.Code, TimeZoneId = site.TimeZoneId, Address = site.Address, ShowBookedBy = site.ShowBookedBy, ShowDeskLabelsOnPlan = site.ShowDeskLabelsOnPlan, PlanDeskFill = site.PlanDeskFill };
        LoadTimeZones();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken cancellationToken)
    {
        // Loaded first: also authorizes the request before any input is processed.
        var current = await service.GetSiteAsync(id, cancellationToken);
        if (this.ToHttpFailure(current) is { } failure)
        {
            return failure;
        }

        if (!scope.CanAdministerSite(id))
        {
            return Forbid();
        }

        Id = id;
        SiteName = current.Value!.Name;
        if (!ModelState.IsValid)
        {
            LoadTimeZones();
            return Page();
        }

        var result = await service.UpdateSiteAsync(id, Input.ToInput(), RowVersion, cancellationToken);
        if (this.ToHttpFailure(result) is { } updateFailure)
        {
            return updateFailure;
        }

        if (!result.Succeeded)
        {
            IsConflict = result.Outcome == AdminOutcome.Conflict;
            ModelState.AddErrors(result);
            LoadTimeZones();
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, "Site saved.");
        return RedirectToPage("Details", new { id });
    }

    private void LoadTimeZones() =>
        ViewData[TimeZonePicker.ViewDataKey] = TimeZonePicker.Options(timeZones, clock.UtcNow, Input.TimeZoneId);
}
