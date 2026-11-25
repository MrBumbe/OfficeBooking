using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Policies;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Web.Pages.Admin.Policies;

/// <summary>Booking policy overview: the global default and the effective policy of every site in scope.</summary>
public class IndexModel(IPolicyAdminService service, IAccessScope scope) : PageModel
{
    public PolicyOverview Overview { get; private set; } = null!;

    /// <summary>Only Global Admins edit the global default.</summary>
    public bool CanEditGlobal => scope.IsGlobalAdmin;

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Overview = await service.GetOverviewAsync(cancellationToken);
}
