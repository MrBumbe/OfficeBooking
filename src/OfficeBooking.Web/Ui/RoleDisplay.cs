using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Web.Ui;

/// <summary>Labels and descriptions of the administrative roles for the UI.</summary>
public static class RoleDisplay
{
    /// <summary>The site roles in the order forms offer them.</summary>
    public static readonly IReadOnlyList<AppRole> SiteRoles = [AppRole.PowerUser, AppRole.SiteManager, AppRole.SiteAdmin];

    public static string Label(AppRole role) => role switch
    {
        AppRole.GlobalAdmin => "Global admin",
        AppRole.SiteAdmin => "Site admin",
        AppRole.SiteManager => "Site manager",
        AppRole.PowerUser => "Power user",
        AppRole.GroupManager => "Group manager",
        _ => role.ToString(),
    };

    public static string Description(AppRole role) => role switch
    {
        AppRole.GlobalAdmin => "Everything, on every site.",
        AppRole.SiteAdmin => "Everything on the site: settings, booking policy, locations and floor plans, who can book, and roles.",
        AppRole.SiteManager => "Books for anyone and for guests, always sees who booked, cancels and moves bookings, site lists and dashboard, manages teams (later also attendance). No locations, policy or roles.",
        AppRole.PowerUser => "Books for anyone and for guests, always sees who booked, cancels and moves bookings, site lists and dashboard. No locations, policy or roles.",
        AppRole.GroupManager => "Owns a team: books for its members and for guests, sees their names, cancels and moves their bookings.",
        _ => string.Empty,
    };

    /// <summary>
    /// After a command posted from a page: success → toast + <paramref name="redirect"/>; 404/403 → that status;
    /// anything else → <c>null</c> (the page shows the errors itself).
    /// </summary>
    public static IActionResult? Completed(this PageModel page, AdminResult result, string successMessage, Func<IActionResult> redirect)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(redirect);

        if (page.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (!result.Succeeded)
        {
            return null;
        }

        page.TempData.AddStatusMessage(StatusLevel.Success, successMessage);
        return redirect();
    }

    /// <summary>For actions without a form of their own (buttons): failures become a danger toast + redirect.</summary>
    public static IActionResult Toast(this PageModel page, AdminResult result, string successMessage, Func<IActionResult> redirect)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (page.Completed(result, successMessage, redirect) is { } done)
        {
            return done;
        }

        page.TempData.AddStatusMessage(
            StatusLevel.Danger,
            result.Outcome == AdminOutcome.Conflict ? AdminResults.ConflictMessage : string.Join(" ", result.Errors.Values));
        return redirect();
    }
}
