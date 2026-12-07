using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Web.Pages;

/// <summary>
/// Friendly page for error status codes without a body (404, 403, ...). Reached through
/// <c>UseStatusCodePagesWithReExecute("/status/{0}")</c>; the original status code is kept.
/// </summary>
[AllowAnonymous]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[IgnoreAntiforgeryToken]
public class StatusModel : PageModel
{
    public int Code { get; private set; }

    public string Heading { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public string Icon { get; private set; } = string.Empty;

    public string IconTone { get; private set; } = string.Empty;

    public string CorrelationId { get; private set; } = string.Empty;

    public bool ShowCorrelationId => Code >= 500;

    // The code comes from the route only: model binding would also read the form of a re-executed POST, and an
    // unreadable form (too large, NUL characters) left the code at 0 → "Page not found" (PT-012).
    public void OnGet()
    {
        var code = int.TryParse(RouteData.Values["code"] as string, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;

        // Direct visits (/status/123) must not answer 200 or arbitrary codes.
        Code = code is >= 400 and <= 599 ? code : StatusCodes.Status404NotFound;
        Response.StatusCode = Code;
        CorrelationId = HttpContext.TraceIdentifier;

        (Heading, Description, Icon, IconTone) = Code switch
        {
            StatusCodes.Status404NotFound => ("Page not found",
                "The page you are looking for does not exist or has been moved.", "bi-signpost-split", ""),
            StatusCodes.Status403Forbidden => ("Access denied",
                "You do not have permission to view this page. Contact an administrator if you think you should.",
                "bi-shield-lock", "is-warning"),
            StatusCodes.Status401Unauthorized => ("Sign-in required",
                "You need to be signed in with your Windows account to use this application.", "bi-person-lock", "is-warning"),
            StatusCodes.Status400BadRequest when AntiforgeryFailureMarker.HasFailed(HttpContext) => ("Page expired",
                "This page was open for a long time or your access changed in the meantime. Go back, reload the page and try again.",
                "bi-arrow-clockwise", "is-warning"),
            StatusCodes.Status413PayloadTooLarge => ("Upload too large",
                "The file or form you sent is larger than this page accepts. Choose a smaller file and try again.",
                "bi-file-earmark-x", "is-warning"),
            >= 500 => ("Something went wrong",
                "The server could not complete your request. Please try again in a moment.", "bi-exclamation-octagon", "is-danger"),
            _ => ("Request could not be processed",
                "The request was not valid. Go back and try again.", "bi-exclamation-circle", "is-warning"),
        };
    }

    // Status code pages re-execute with the original method.
    public void OnPost() => OnGet();
}
