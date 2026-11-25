using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace OfficeBooking.Web.Pages;

/// <summary>
/// Friendly error page used by the exception handler (non-Development). Shows only the correlation id –
/// the same value logs are enriched with (<see cref="HttpContext.TraceIdentifier"/>, ARCHITECTURE §7) –
/// never exception details.
/// </summary>
[AllowAnonymous]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[IgnoreAntiforgeryToken]
public class ErrorModel : PageModel
{
    public string CorrelationId { get; private set; } = string.Empty;

    public void OnGet() => CorrelationId = HttpContext.TraceIdentifier;

    // The exception handler re-executes with the original method, so POST/PUT/... must render too.
    public void OnPost() => OnGet();
}
