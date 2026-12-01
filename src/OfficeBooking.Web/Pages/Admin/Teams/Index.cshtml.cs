using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Teams;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Users;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Teams;

/// <summary>
/// Teams of a site and their Group Managers (T27, ADR-053). Site Managers, Site Admins and Global Admins create teams; a
/// Group Manager sees their own teams read-only. Every rule is enforced by <see cref="ITeamAdminService"/> against the
/// site read from the database (the folder policy only lets admins of any kind in).
/// </summary>
public class IndexModel(ITeamAdminService service, IProfileService profile) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "site")]
    public Guid? SiteId { get; set; }

    public TeamsOverview Overview { get; private set; } = new([], null, null, false, []);

    public CreateTeamInput Create { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        return Page();
    }

    /// <summary>Person picker: <c>?handler=Users&amp;site=…&amp;q=…</c> → "Display Name (DOMAIN\name)" texts (team managers only).</summary>
    public async Task<IActionResult> OnGetUsersAsync([FromQuery] string? q, CancellationToken cancellationToken)
    {
        var found = SiteId is { } siteId ? await service.SearchUsersAsync(siteId, q, cancellationToken) : [];
        return new JsonResult(found.Select(u => u.Text));
    }

    public async Task<IActionResult> OnPostCreateAsync([Bind(Prefix = nameof(Create))] CreateTeamInput input, CancellationToken cancellationToken)
    {
        Create = input ?? new CreateTeamInput();
        if (ModelState.IsValid && SiteId is { } siteId)
        {
            var result = await service.CreateAsync(siteId, Create.Manager, Create.Name, cancellationToken);
            if (this.ToHttpFailure(result) is { } failure)
            {
                return failure;
            }

            if (result.Succeeded)
            {
                TempData.AddStatusMessage(StatusLevel.Success, "Team created. Add its members now.");
                return RedirectToPage("Details", new { id = result.Value });
            }

            ModelState.AddErrors(result, nameof(Create));
        }

        await LoadAsync(cancellationToken);
        return Page();
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (SiteId is null)
        {
            var home = await profile.GetHomeSiteIdAsync(cancellationToken);
            var overview = await service.GetOverviewAsync(home, cancellationToken);
            Overview = overview;
            SiteId = overview.SiteId;
            return;
        }

        Overview = await service.GetOverviewAsync(SiteId, cancellationToken);
        SiteId = Overview.SiteId;
    }

    /// <summary>"Create a team" form.</summary>
    public sealed class CreateTeamInput
    {
        [Required(ErrorMessage = "Pick the group manager.")]
        [StringLength(400)]
        [Display(Name = "Group manager")]
        public string? Manager { get; set; }

        [StringLength(Team.NameMaxLength)]
        [Display(Name = "Team name (optional)")]
        public string? Name { get; set; }
    }
}
