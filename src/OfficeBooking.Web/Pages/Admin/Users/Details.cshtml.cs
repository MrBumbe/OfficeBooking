using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Teams;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Users;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Users;

/// <summary>
/// One user: directory data, roles in the viewer's scope, grant/revoke site roles, Global Admin, refresh from AD and
/// deactivate/reactivate (Global Admin). Every rule is enforced by <see cref="IUserAdminService"/>.
/// </summary>
public class DetailsModel(IUserAdminService service, ITeamAdminService teams, IAccessScope scope) : PageModel
{
    public UserAdminDetails Details { get; private set; } = null!;

    /// <summary>The user's teams on sites where the viewer manages teams (T27).</summary>
    public UserTeams Teams { get; private set; } = new([], []);

    public bool IsGlobalAdmin => scope.IsGlobalAdmin;

    [BindProperty]
    public GrantRoleInput Grant { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken) =>
        await LoadAsync(id, cancellationToken) ?? Page();

    public async Task<IActionResult> OnPostGrantAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return await LoadAsync(id, cancellationToken) ?? Page();
        }

        var result = await service.GrantSiteRoleAsync(id, Grant.SiteId!.Value, Grant.Role!.Value, cancellationToken);
        if (this.Completed(result, $"{RoleDisplay.Label(Grant.Role.Value)} role granted.", () => RedirectToPage("Details", new { id })) is { } done)
        {
            return done;
        }

        ModelState.AddErrors(result, nameof(Grant));
        return await LoadAsync(id, cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostRevokeAsync(Guid id, Guid assignmentId, CancellationToken cancellationToken)
    {
        // The assignment must belong to this user; the service authorizes it by its own site.
        var details = await service.GetUserAsync(id, cancellationToken);
        if (this.ToHttpFailure(details) is { } failure)
        {
            return failure;
        }

        if (details.Value!.GlobalAdminAssignmentId != assignmentId && details.Value.SiteRoles.All(r => r.AssignmentId != assignmentId))
        {
            return NotFound();
        }

        return this.Toast(await service.RevokeAssignmentAsync(assignmentId, cancellationToken), "Role removed.", () => RedirectToPage("Details", new { id }));
    }

    public async Task<IActionResult> OnPostGlobalAdminAsync(Guid id, bool grant, CancellationToken cancellationToken) =>
        this.Toast(
            await service.SetGlobalAdminAsync(id, grant, cancellationToken),
            grant ? "Global admin granted." : "Global admin removed.",
            () => RedirectToPage("Details", new { id }));

    public async Task<IActionResult> OnPostRefreshAsync(Guid id, CancellationToken cancellationToken) =>
        this.Toast(
            await service.RefreshFromDirectoryAsync(id, cancellationToken),
            "Directory data refreshed.",
            () => RedirectToPage("Details", new { id }));

    public async Task<IActionResult> OnPostDeactivateAsync(Guid id, CancellationToken cancellationToken) =>
        this.Toast(
            await service.SetUserActiveAsync(id, active: false, cancellationToken),
            "User deactivated. They can no longer use the app.",
            () => RedirectToPage("Details", new { id }));

    public async Task<IActionResult> OnPostReactivateAsync(Guid id, CancellationToken cancellationToken) =>
        this.Toast(
            await service.SetUserActiveAsync(id, active: true, cancellationToken),
            "User reactivated.",
            () => RedirectToPage("Details", new { id }));

    private async Task<IActionResult?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetUserAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Details = result.Value!;
        Teams = await teams.GetUserTeamsAsync(id, cancellationToken);
        return null;
    }

    /// <summary>"Grant a site role" form.</summary>
    public sealed class GrantRoleInput
    {
        [Required(ErrorMessage = "Choose a site.")]
        [Display(Name = "Site")]
        public Guid? SiteId { get; set; }

        [Required(ErrorMessage = "Choose a role.")]
        [Display(Name = "Role")]
        public AppRole? Role { get; set; } = AppRole.SiteManager;
    }
}
