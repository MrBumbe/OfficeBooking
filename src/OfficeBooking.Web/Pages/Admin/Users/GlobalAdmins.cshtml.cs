using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Domain.Users;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Users;

/// <summary>
/// Everything that grants Global Admin (ADR-025): groups from server configuration (read-only), AD groups managed here
/// and users with an assignment. Global Admins only.
/// </summary>
[Authorize(Policy = AppPolicies.RequireGlobalAdmin)]
public class GlobalAdminsModel(IUserAdminService service) : PageModel
{
    public GlobalAdminOverview Overview { get; private set; } = null!;

    [BindProperty]
    public AddGroupInput AddGroup { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) ?? Page();

    public async Task<IActionResult> OnPostAddGroupAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return await LoadAsync(cancellationToken) ?? Page();
        }

        var result = await service.AddGroupMappingAsync(AddGroup.GroupName, AppRole.GlobalAdmin, siteId: null, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (result.Succeeded)
        {
            TempData.AddStatusMessage(
                result.Value!.VerifiedInDirectory ? StatusLevel.Success : StatusLevel.Warning,
                result.Value.VerifiedInDirectory
                    ? $"Members of {AddGroup.GroupName} are now Global admins."
                    : $"{AddGroup.GroupName} was added, but the directory could not be reached to confirm that the group exists. Check the name.");
            return RedirectToPage("GlobalAdmins");
        }

        ModelState.AddErrors(result, nameof(AddGroup));
        return await LoadAsync(cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostRemoveGroupAsync(Guid mappingId, CancellationToken cancellationToken) =>
        this.Toast(await service.RemoveGroupMappingAsync(mappingId, cancellationToken), "Group removed.", () => RedirectToPage("GlobalAdmins"));

    private async Task<IActionResult?> LoadAsync(CancellationToken cancellationToken)
    {
        var result = await service.GetGlobalAdminsAsync(cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Overview = result.Value!;
        return null;
    }

    /// <summary>"Add an AD group" form.</summary>
    public sealed class AddGroupInput
    {
        [Required(ErrorMessage = "Enter the group's name.")]
        [StringLength(RoleGroupMapping.GroupNameMaxLength)]
        [Display(Name = "AD group")]
        public string? GroupName { get; set; }
    }
}
