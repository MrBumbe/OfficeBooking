using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Domain.Users;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Web.Pages.Admin;

/// <summary>An entry on the admin start page (and in the Admin menu).</summary>
/// <param name="Group">Menu/start page group heading.</param>
/// <param name="Icon">Bootstrap Icons class.</param>
/// <param name="Title">Section name.</param>
/// <param name="Description">One-line description on the start page.</param>
/// <param name="MinimumLevel">Lowest admin role that sees the section.</param>
/// <param name="Page">Razor page once the feature exists; <c>null</c> = not available yet.</param>
/// <param name="ForGroupManagers">Also shown to Group Managers whose highest level is below <paramref name="MinimumLevel"/> (e.g. a Power User owning a team).</param>
public sealed record AdminSection(string Group, string Icon, string Title, string Description, AdminLevel MinimumLevel, string? Page = null, bool ForGroupManagers = false)
{
    public bool GlobalAdminOnly => MinimumLevel == AdminLevel.GlobalAdmin;
}

/// <summary>Admin start page: what the user administers and the available admin sections. Requires any admin role (folder policy).</summary>
public class IndexModel(IAdminOverviewQueries queries, IHolidayCalendarAdminService holidays, IHolidayBookingFlags holidayBookings) : PageModel
{
    /// <summary>All admin sections; later tasks set <see cref="AdminSection.Page"/> as the pages arrive.</summary>
    public static readonly IReadOnlyList<AdminSection> AllSections =
    [
        new("Bookings", "bi-calendar-week", "Site bookings", "All bookings of your sites – or of your teams – and who can book there.", AdminLevel.GroupManager, Page: "/Admin/Bookings/Index"),
        new("Bookings", "bi-diagram-3", "Teams", "Teams and their group managers; group managers see their own teams.", AdminLevel.GroupManager, Page: "/Admin/Teams/Index"),
        new("Bookings", "bi-person-check", "Attendance", "Booked days per person, team and month; group managers see their own teams.", AdminLevel.SiteManager, Page: "/Admin/Attendance/Index", ForGroupManagers: true),
        new("Bookings", "bi-graph-up", "Dashboard", "Bookings, occupancy, most used desks and most active users.", AdminLevel.PowerUser, Page: "/Admin/Dashboard/Index"),
        new("Bookings", "bi-file-earmark-arrow-down", "Monthly report", "A month of one site to print or save as PDF, or as CSV – overview and attendance, as your role allows.", AdminLevel.PowerUser, Page: "/Admin/Reports/Index", ForGroupManagers: true),
        new("Locations", "bi-buildings", "Locations", "Sites, buildings, floors, areas, desks and floor plans.", AdminLevel.SiteAdmin, Page: "/Admin/Sites/Index"),
        new("Locations", "bi-calendar-heart", "Public holidays", "Holiday calendars that sites follow: generate years, import files.", AdminLevel.GlobalAdmin, Page: "/Admin/Holidays/Index"),
        new("Locations", "bi-sliders", "Booking policies", "Booking modes, limits and cancellation rules per site.", AdminLevel.SiteAdmin, Page: "/Admin/Policies/Index"),
        new("People & operations", "bi-people", "Users & roles", "Find users, assign site roles, AD groups.", AdminLevel.SiteAdmin, Page: "/Admin/Users/Index"),
        new("People & operations", "bi-journal-text", "System logs", "Errors and warnings with correlation ids.", AdminLevel.SiteAdmin, Page: "/Admin/Logs/Index"),
        new("People & operations", "bi-clock-history", "Audit log", "Who changed what, and when.", AdminLevel.SiteAdmin, Page: "/Admin/Audit/Index"),
        new("People & operations", "bi-gear-wide-connected", "System settings", "Retention and application-wide settings.", AdminLevel.GlobalAdmin, Page: "/Admin/Settings/Index"),
    ];

    public AdminLevel Level { get; private set; }

    public IReadOnlyList<AdministeredSite> Sites { get; private set; } = [];

    public IReadOnlyList<AdminSection> Sections { get; private set; } = [];

    /// <summary>Holiday years missing from calendars in use (T33) – Global Admins only, empty for everyone else.</summary>
    public IReadOnlyList<MissingHolidayYear> MissingHolidays { get; private set; } = [];

    /// <summary>Unconfirmed bookings on holidays of the sites the user administers (T34) – empty below Site Admin.</summary>
    public IReadOnlyList<HolidayBookingFlag> HolidayBookings { get; private set; } = [];

    /// <summary>Sections visible to a user with the given admin level (and Group Manager ownership).</summary>
    public static IReadOnlyList<AdminSection> VisibleSections(AdminLevel level, bool isGroupManager = false) =>
        level == AdminLevel.None ? [] : [.. AllSections.Where(s => level >= s.MinimumLevel || (isGroupManager && s.ForGroupManagers))];

    /// <summary>Sections visible to the signed-in user.</summary>
    public static IReadOnlyList<AdminSection> VisibleSections(System.Security.Claims.ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return VisibleSections(user.GetAdminLevel(), user.HasClaim(AppClaimTypes.Role, AppRoles.GroupManager));
    }

    /// <summary>A site's role badge is shown when the role on that site is lower than the user's highest role.</summary>
    public static bool ShowsRoleBadge(AppRole roleOnSite, AdminLevel level) => roleOnSite switch
    {
        AppRole.SiteManager => level > AdminLevel.SiteManager,
        AppRole.PowerUser => level > AdminLevel.PowerUser,
        AppRole.GroupManager => level > AdminLevel.GroupManager,
        _ => false,
    };

    /// <summary>Badge text for an admin level.</summary>
    public static string RoleLabel(AdminLevel level) => level switch
    {
        AdminLevel.GlobalAdmin => "Global admin",
        AdminLevel.SiteAdmin => "Site admin",
        AdminLevel.SiteManager => "Site manager",
        AdminLevel.PowerUser => "Power user",
        AdminLevel.GroupManager => "Group manager",
        _ => "User",
    };

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Level = User.GetAdminLevel();
        Sites = await queries.ListAdministeredSitesAsync(cancellationToken);
        Sections = VisibleSections(User);
        MissingHolidays = await holidays.GetMissingAsync(cancellationToken);
        HolidayBookings = await holidayBookings.GetAsync(cancellationToken: cancellationToken);
    }
}
