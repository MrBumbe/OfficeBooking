using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Web.Pages.Admin;

/// <summary>An entry on the admin start page (and in the Admin menu).</summary>
/// <param name="Group">Menu/start page group heading.</param>
/// <param name="Icon">Bootstrap Icons class.</param>
/// <param name="Title">Section name.</param>
/// <param name="Description">One-line description on the start page.</param>
/// <param name="GlobalAdminOnly">Shown to Global Admins only.</param>
/// <param name="Page">Razor page once the feature exists; <c>null</c> = not available yet.</param>
public sealed record AdminSection(string Group, string Icon, string Title, string Description, bool GlobalAdminOnly, string? Page = null);

/// <summary>Admin start page: what the user administers and the available admin sections. Requires any admin role (folder policy).</summary>
public class IndexModel(IAdminOverviewQueries queries, IAccessScope scope) : PageModel
{
    /// <summary>All admin sections; later tasks set <see cref="AdminSection.Page"/> as the pages arrive.</summary>
    public static readonly IReadOnlyList<AdminSection> AllSections =
    [
        new("Locations", "bi-buildings", "Sites & buildings", "Sites, time zones and buildings.", GlobalAdminOnly: false, Page: "/Admin/Sites/Index"),
        new("Locations", "bi-grid-3x3", "Floors, areas & desks", "Floor structure, desks and bookable resources.", GlobalAdminOnly: false),
        new("Locations", "bi-sliders", "Booking policies", "Booking modes, limits and cancellation rules per site.", GlobalAdminOnly: false),
        new("People & operations", "bi-people", "Users & roles", "Find users and assign site administrators.", GlobalAdminOnly: false),
        new("People & operations", "bi-journal-text", "System logs", "Errors and warnings with correlation ids.", GlobalAdminOnly: false),
        new("People & operations", "bi-clock-history", "Audit log", "Who changed what, and when.", GlobalAdminOnly: false),
        new("People & operations", "bi-gear-wide-connected", "System settings", "Retention and application-wide settings.", GlobalAdminOnly: true, Page: "/Admin/Settings/Index"),
    ];

    public bool IsGlobalAdmin => scope.IsGlobalAdmin;

    public IReadOnlyList<AdministeredSite> Sites { get; private set; } = [];

    public IReadOnlyList<AdminSection> Sections { get; private set; } = [];

    /// <summary>Sections visible to a user with the given role.</summary>
    public static IReadOnlyList<AdminSection> VisibleSections(bool isGlobalAdmin) =>
        [.. AllSections.Where(s => isGlobalAdmin || !s.GlobalAdminOnly)];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Sites = await queries.ListAdministeredSitesAsync(cancellationToken);
        Sections = VisibleSections(scope.IsGlobalAdmin);
    }
}
