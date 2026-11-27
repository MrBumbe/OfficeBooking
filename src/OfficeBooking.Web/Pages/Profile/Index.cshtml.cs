using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Users;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Profile;

/// <summary>
/// The signed-in user's own directory data (read-only; maintained in Active Directory) and home site (T17k): the only
/// site the user can book on, or one of them chosen here.
/// </summary>
public class IndexModel(IUserQueries users, IDeskAvailabilityQueries locations, IProfileService profile) : PageModel
{
    public UserProfile Profile { get; private set; } = null!;

    /// <summary>Sites the user can book on (with desks).</summary>
    public IReadOnlyList<SiteOption> Sites { get; private set; } = [];

    /// <summary>Effective home site: the chosen one if still reachable, else the first site.</summary>
    public Guid? HomeSiteId { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // The fallback policy guarantees a provisioned user; the row can only vanish in a test database.
        var userId = User.GetUserId();
        var found = userId is null ? null : await users.GetProfileAsync(userId.Value, cancellationToken);
        if (found is null)
        {
            return Forbid();
        }

        Profile = found;
        var bookable = await locations.GetLocationsAsync(cancellationToken);
        Sites = bookable.Sites;
        var stored = await profile.GetHomeSiteIdAsync(cancellationToken);
        HomeSiteId = (bookable.FindSite(stored) ?? Sites.FirstOrDefault())?.Id;
        return Page();
    }

    public async Task<IActionResult> OnPostHomeSiteAsync(Guid? siteId, CancellationToken cancellationToken)
    {
        var result = await profile.SetHomeSiteAsync(siteId, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        TempData.AddStatusMessage(
            result.Succeeded ? StatusLevel.Success : StatusLevel.Danger,
            result.Succeeded ? "Home site saved." : string.Join(" ", result.Errors.Values));
        return RedirectToPage();
    }
}
