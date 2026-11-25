using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>Sites in the user's scope (T10). Global Admins also get "New site".</summary>
public class IndexModel(ILocationAdminService service, IAccessScope scope) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public bool ShowInactive { get; set; }

    public bool CanCreate => scope.IsGlobalAdmin;

    public IReadOnlyList<SiteListItem> Sites { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Sites = await service.ListSitesAsync(ShowInactive, cancellationToken);
}
