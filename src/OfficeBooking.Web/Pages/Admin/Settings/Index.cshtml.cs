using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Web.Pages.Admin.Settings;

/// <summary>System settings (placeholder until T20). Global Admins only – on top of the /Admin folder policy.</summary>
[Authorize(Policy = AppPolicies.RequireGlobalAdmin)]
public class IndexModel : PageModel
{
    public void OnGet()
    {
    }
}
