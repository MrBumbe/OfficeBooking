using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Users;

/// <summary>User list with search and paging (T13). Global Admins and Site Admins (folder policy + service check).</summary>
public class IndexModel(IUserAdminService service, IAccessScope scope) : PageModel
{
    /// <summary>Search text (username, display name or e-mail).</summary>
    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Query { get; set; }

    [BindProperty(SupportsGet = true, Name = "inactive")]
    public bool IncludeInactive { get; set; }

    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNumber { get; set; } = 1;

    public bool IsGlobalAdmin => scope.IsGlobalAdmin;

    public PagedResult<UserListItem> Result { get; private set; } = new([], 1, UserAdminService.PageSize, 0);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var result = await service.ListUsersAsync(new UserSearch(Query, IncludeInactive, PageNumber), cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Result = result.Value!;
        return Page();
    }
}
