using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Teams;
using OfficeBooking.Domain.Users;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Teams;

/// <summary>
/// One team (T27, ADR-053): its Group Manager, name, members (people and AD groups) and the people they resolve to, with
/// "member of n teams" and "no booking access of their own" markers. Changes for team managers of the site only; the Group
/// Manager sees the page read-only. The service authorizes every command by the team's site from the database.
/// </summary>
public class DetailsModel(ITeamAdminService service) : PageModel
{
    public TeamDetails Team { get; private set; } = null!;

    /// <summary>Page of the people list (T25: a team with a large AD group can resolve to thousands of people).</summary>
    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNumber { get; set; } = 1;

    /// <summary>People per page.</summary>
    public const int PageSize = 100;

    public int PageCount => Team is null || Team.People.Count == 0 ? 1 : (Team.People.Count + PageSize - 1) / PageSize;

    /// <summary>The people of the current page.</summary>
    public IEnumerable<TeamPerson> ShownPeople =>
        Team.People.Skip((Math.Clamp(PageNumber, 1, PageCount) - 1) * PageSize).Take(PageSize);

    public RenameInput Rename { get; set; } = new();

    public ManagerInput Manager { get; set; } = new();

    public AddUserInput AddUser { get; set; } = new();

    public AddGroupInput AddGroup { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken) =>
        await LoadAsync(id, cancellationToken) ?? Page();

    /// <summary>Person picker (team managers of the team's site only).</summary>
    public async Task<IActionResult> OnGetUsersAsync(Guid id, [FromQuery] string? q, CancellationToken cancellationToken)
    {
        var team = await service.GetAsync(id, cancellationToken);
        if (!team.Succeeded || !team.Value!.CanManage)
        {
            return new JsonResult(Array.Empty<string>());
        }

        var found = await service.SearchUsersAsync(team.Value.SiteId, q, cancellationToken);
        return new JsonResult(found.Select(u => u.Text));
    }

    public async Task<IActionResult> OnPostRenameAsync(Guid id, [Bind(Prefix = nameof(Rename))] RenameInput input, CancellationToken cancellationToken)
    {
        Rename = input ?? new RenameInput();
        if (!ModelState.IsValid)
        {
            return await LoadAsync(id, cancellationToken) ?? Page();
        }

        var result = await service.RenameAsync(id, Rename.Name, cancellationToken);
        return await DoneAsync(id, result, Rename.Name is null ? "The team name was removed." : "Team renamed.", nameof(Rename), cancellationToken);
    }

    public async Task<IActionResult> OnPostManagerAsync(Guid id, [Bind(Prefix = nameof(Manager))] ManagerInput input, CancellationToken cancellationToken)
    {
        Manager = input ?? new ManagerInput();
        if (!ModelState.IsValid)
        {
            return await LoadAsync(id, cancellationToken) ?? Page();
        }

        var result = await service.ChangeManagerAsync(id, Manager.Manager, cancellationToken);
        return await DoneAsync(id, result, "Group manager changed.", nameof(Manager), cancellationToken);
    }

    public async Task<IActionResult> OnPostAddUserAsync(Guid id, [Bind(Prefix = nameof(AddUser))] AddUserInput input, CancellationToken cancellationToken)
    {
        AddUser = input ?? new AddUserInput();
        if (!ModelState.IsValid)
        {
            return await LoadAsync(id, cancellationToken) ?? Page();
        }

        var result = await service.AddUserAsync(id, AddUser.User, cancellationToken);
        return await DoneAsync(id, result, "Member added.", nameof(AddUser), cancellationToken);
    }

    public async Task<IActionResult> OnPostAddGroupAsync(Guid id, [Bind(Prefix = nameof(AddGroup))] AddGroupInput input, CancellationToken cancellationToken)
    {
        AddGroup = input ?? new AddGroupInput();
        if (!ModelState.IsValid)
        {
            return await LoadAsync(id, cancellationToken) ?? Page();
        }

        var result = await service.AddGroupAsync(id, AddGroup.GroupName, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (result.Succeeded)
        {
            TempData.AddStatusMessage(
                result.Value ? StatusLevel.Success : StatusLevel.Warning,
                result.Value
                    ? $"Members of {AddGroup.GroupName} are now in the team."
                    : $"{AddGroup.GroupName} was added, but the directory could not be reached to confirm that the group exists. Check the name.");
            return RedirectToPage("Details", new { id });
        }

        ModelState.AddErrors(result, nameof(AddGroup));
        return await LoadAsync(id, cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostRemoveMemberAsync(Guid id, Guid memberId, CancellationToken cancellationToken)
    {
        if (await LoadAsync(id, cancellationToken) is { } page)
        {
            return page;
        }

        if (Team.Members.All(m => m.Id != memberId))
        {
            return NotFound(); // only members listed on this team's page (the service authorizes by the member's team)
        }

        var result = await service.RemoveMemberAsync(memberId, cancellationToken);
        return this.Toast(result, "Member removed.", () => RedirectToPage("Details", new { id }));
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await LoadAsync(id, cancellationToken) is { } page)
        {
            return page;
        }

        var siteId = Team.SiteId;
        var result = await service.DeleteAsync(id, cancellationToken);
        return this.Toast(result, $"Team {Team.DisplayName} deleted.", () => RedirectToPage("Index", new { site = siteId }));
    }

    private async Task<IActionResult> DoneAsync(Guid id, AdminResult result, string message, string prefix, CancellationToken cancellationToken)
    {
        if (this.Completed(result, message, () => RedirectToPage("Details", new { id })) is { } done)
        {
            return done;
        }

        ModelState.AddErrors(result, prefix);
        return await LoadAsync(id, cancellationToken) ?? Page();
    }

    private async Task<IActionResult?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Team = result.Value!;
        return null;
    }

    public sealed class RenameInput
    {
        [StringLength(Domain.Users.Team.NameMaxLength)]
        [Display(Name = "Team name")]
        public string? Name { get; set; }
    }

    public sealed class ManagerInput
    {
        [Required(ErrorMessage = "Pick the new group manager.")]
        [StringLength(400)]
        [Display(Name = "New group manager")]
        public string? Manager { get; set; }
    }

    public sealed class AddUserInput
    {
        [Required(ErrorMessage = "Pick a person.")]
        [StringLength(400)]
        [Display(Name = "Person")]
        public string? User { get; set; }
    }

    public sealed class AddGroupInput
    {
        [Required(ErrorMessage = "Enter the group's name.")]
        [StringLength(RoleGroupMapping.GroupNameMaxLength)]
        [Display(Name = "AD group")]
        public string? GroupName { get; set; }
    }
}
