using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Bookings;
using OfficeBooking.Application.Users;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Bookings;

/// <summary>
/// Users who can book on a site and how they reach it (T17n, ADR-049) – read only, for the site's Site Managers, Site
/// Admins and Global Admins. A user links to their bookings in the site bookings list.
/// </summary>
public class PeopleModel(ISiteUsersQueries queries, IAdminOverviewQueries overview, IProfileService profile) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "site")]
    public Guid? SiteId { get; set; }

    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Query { get; set; }

    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNumber { get; set; } = 1;

    public IReadOnlyList<AdministeredSite> Sites { get; private set; } = [];

    /// <summary>The list; <c>null</c> when the user manages no site.</summary>
    public SiteUsersList? List { get; private set; }

    /// <summary>Site Admins / Global Admins may open the user's admin page (<c>/Admin/Users</c>, ADR-032).</summary>
    public bool CanOpenUsers { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        CanOpenUsers = User.GetAdminLevel() >= AdminLevel.SiteAdmin;
        Sites = await overview.ListAdministeredSitesAsync(cancellationToken);
        if (SiteId is null)
        {
            var home = await profile.GetHomeSiteIdAsync(cancellationToken);
            SiteId = (Sites.FirstOrDefault(s => s.Id == home) ?? Sites.FirstOrDefault(s => s.IsActive) ?? Sites.FirstOrDefault())?.Id;
            if (SiteId is null)
            {
                return Page();
            }
        }

        var result = await queries.GetUsersAsync(SiteId.Value, Query, PageNumber, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        List = result.Value!;
        return Page();
    }

    /// <summary>Badge text for a way of reaching the site, with the grant's last day.</summary>
    public static string SourceLabel(SiteReachSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.LastDay is { } day
            ? $"{source.Label} until {day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}"
            : source.Label;
    }

    public static string SourceClass(SiteReachSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Kind switch
        {
            SiteReachKind.Role => "ob-role-badge",
            SiteReachKind.UserGrant => "text-bg-success",
            SiteReachKind.Unverified => "text-bg-warning",
            _ => "text-bg-light border",
        };
    }
}
