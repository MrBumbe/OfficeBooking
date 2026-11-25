using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Users;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Web.Pages.Profile;

/// <summary>The signed-in user's own directory data (read-only; maintained in Active Directory).</summary>
public class IndexModel(IUserQueries users) : PageModel
{
    public UserProfile Profile { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // The fallback policy guarantees a provisioned user; the row can only vanish in a test database.
        var userId = User.GetUserId();
        var profile = userId is null ? null : await users.GetProfileAsync(userId.Value, cancellationToken);
        if (profile is null)
        {
            return Forbid();
        }

        Profile = profile;
        return Page();
    }
}
