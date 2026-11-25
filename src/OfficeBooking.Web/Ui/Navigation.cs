using Microsoft.AspNetCore.Mvc.Rendering;

namespace OfficeBooking.Web.Ui;

/// <summary>Helpers for highlighting the current section in the navbar.</summary>
public static class Navigation
{
    /// <summary>
    /// True when the current Razor page is <paramref name="page"/> or lives below it
    /// (e.g. <c>/Admin</c> matches <c>/Admin/Sites/Index</c>). <c>/Index</c> only matches itself.
    /// </summary>
    public static bool IsActive(this ViewContext viewContext, string page)
    {
        ArgumentNullException.ThrowIfNull(viewContext);
        ArgumentException.ThrowIfNullOrEmpty(page);

        var current = viewContext.RouteData.Values["page"] as string;
        if (string.IsNullOrEmpty(current))
        {
            return false;
        }

        if (string.Equals(current, page, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var section = page.EndsWith("/Index", StringComparison.OrdinalIgnoreCase) ? page[..^"/Index".Length] : page;
        return section.Length > 0 && current.StartsWith(section + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns <c>" active"</c> for the current section, to append to a <c>nav-link</c> class.</summary>
    public static string ActiveClass(this ViewContext viewContext, string page) =>
        viewContext.IsActive(page) ? " active" : string.Empty;
}
