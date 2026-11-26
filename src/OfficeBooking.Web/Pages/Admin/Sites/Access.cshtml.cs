using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Domain.Users;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>
/// Who administers and manages a site (T13, ADR-025/032): users and AD groups as Site Admin or Site Manager.
/// Site Admins of the site and Global Admins (page policy + service check on the site read from the database).
/// </summary>
public class AccessModel(IUserAdminService service) : PageModel
{
    public SiteAccessDetails Access { get; private set; } = null!;

    // Two forms on one page: each handler binds (and validates) only its own form via [Bind(Prefix)].
    public AddUserInput AddUser { get; set; } = new();

    public AddGroupInput AddGroup { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(Guid siteId, CancellationToken cancellationToken) =>
        await LoadAsync(siteId, cancellationToken) ?? Page();

    public async Task<IActionResult> OnPostAddUserAsync(Guid siteId, [Bind(Prefix = nameof(AddUser))] AddUserInput input, CancellationToken cancellationToken)
    {
        AddUser = input ?? new AddUserInput();
        if (!ModelState.IsValid)
        {
            return await LoadAsync(siteId, cancellationToken) ?? Page();
        }

        var result = await service.GrantSiteRoleByUsernameAsync(siteId, AddUser.Username, AddUser.Role!.Value, cancellationToken);
        if (this.Completed(result, $"{AddUser.Username} is now {RoleDisplay.Label(AddUser.Role.Value).ToLowerInvariant()}.", () => RedirectToPage("Access", new { siteId })) is { } done)
        {
            return done;
        }

        ModelState.AddErrors(result, nameof(AddUser));
        return await LoadAsync(siteId, cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostAddGroupAsync(Guid siteId, [Bind(Prefix = nameof(AddGroup))] AddGroupInput input, CancellationToken cancellationToken)
    {
        AddGroup = input ?? new AddGroupInput();
        if (!ModelState.IsValid)
        {
            return await LoadAsync(siteId, cancellationToken) ?? Page();
        }

        var result = await service.AddGroupMappingAsync(AddGroup.GroupName, AddGroup.Role!.Value, siteId, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (result.Succeeded)
        {
            TempData.AddStatusMessage(
                result.Value!.VerifiedInDirectory ? StatusLevel.Success : StatusLevel.Warning,
                result.Value.VerifiedInDirectory
                    ? $"Members of {AddGroup.GroupName} are now {RoleDisplay.Label(AddGroup.Role.Value).ToLowerInvariant()}s."
                    : $"{AddGroup.GroupName} was added, but the directory could not be reached to confirm that the group exists. Check the name.");
            return RedirectToPage("Access", new { siteId });
        }

        ModelState.AddErrors(result, nameof(AddGroup));
        return await LoadAsync(siteId, cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostRemoveUserAsync(Guid siteId, Guid assignmentId, CancellationToken cancellationToken)
    {
        var page = await LoadAsync(siteId, cancellationToken);
        if (page is not null)
        {
            return page;
        }

        // Only assignments listed on this site's page (the service authorizes by the assignment's own site).
        if (Access.Users.All(u => u.AssignmentId != assignmentId))
        {
            return NotFound();
        }

        return this.Toast(await service.RevokeAssignmentAsync(assignmentId, cancellationToken), "Role removed.", () => RedirectToPage("Access", new { siteId }));
    }

    public async Task<IActionResult> OnPostRemoveGroupAsync(Guid siteId, Guid mappingId, CancellationToken cancellationToken)
    {
        var page = await LoadAsync(siteId, cancellationToken);
        if (page is not null)
        {
            return page;
        }

        if (Access.Groups.All(g => g.Id != mappingId))
        {
            return NotFound();
        }

        return this.Toast(await service.RemoveGroupMappingAsync(mappingId, cancellationToken), "Group removed.", () => RedirectToPage("Access", new { siteId }));
    }

    private async Task<IActionResult?> LoadAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var result = await service.GetSiteAccessAsync(siteId, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Access = result.Value!;
        return null;
    }

    /// <summary>"Add a user" form.</summary>
    public sealed class AddUserInput
    {
        [Required(ErrorMessage = "Enter the user's sign-in name.")]
        [StringLength(Domain.Users.User.DomainUsernameMaxLength)]
        [Display(Name = "Sign-in name")]
        public string? Username { get; set; }

        [Required(ErrorMessage = "Choose a role.")]
        public AppRole? Role { get; set; } = AppRole.SiteManager;
    }

    /// <summary>"Add an AD group" form.</summary>
    public sealed class AddGroupInput
    {
        [Required(ErrorMessage = "Enter the group's name.")]
        [StringLength(RoleGroupMapping.GroupNameMaxLength)]
        [Display(Name = "AD group")]
        public string? GroupName { get; set; }

        [Required(ErrorMessage = "Choose a role.")]
        public AppRole? Role { get; set; } = AppRole.SiteManager;
    }
}
