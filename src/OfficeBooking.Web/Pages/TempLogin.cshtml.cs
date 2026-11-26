using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Web.Pages;

/// <summary>
/// Temporary demo login for the external PoC test (ADR-023, ADR-044). Answers only on a configured demo host while the
/// demo login is enabled (404 everywhere else); local demo accounts only – never AD credentials.
/// </summary>
[AllowAnonymous]
[EnableRateLimiting(DemoLoginDefaults.RateLimitPolicy)]
public class TempLoginModel(DemoLoginGate gate, ILogger<TempLoginModel> logger) : PageModel
{
    private const int MaxLoggedUsernameLength = 64;

    [BindProperty]
    public LoginInput Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    /// <summary>The demo period has ended – no form, only a notice.</summary>
    public bool Ended { get; private set; }

    public DateTimeOffset? ExpiresAt => gate.Options.ExpiresAt;

    public bool IsSignedIn => User.IsDemoLogin();

    public IActionResult OnGet()
    {
        if (!gate.IsDemoHost(Request))
        {
            return NotFound();
        }

        Ended = !gate.IsOpen;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!gate.IsDemoHost(Request))
        {
            return NotFound();
        }

        using var scope = logger.BeginOperation("Identity", "DemoLogin");
        var attempted = Truncate(Input.Username);
        if (!gate.IsOpen)
        {
            Ended = true;
            logger.LogWarning("Demo login for {AttemptedUsername} rejected: the demo period has ended", attempted);
            return Page();
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var account = gate.CheckCredentials(Input.Username, Input.Password);
        if (account is null)
        {
            logger.LogWarning("Demo login failed for {AttemptedUsername} from {ClientIp}", attempted, HttpContext.Connection.RemoteIpAddress?.ToString());
            ModelState.AddModelError(string.Empty, "Invalid username or password.");
            Input.Password = string.Empty;
            return Page();
        }

        await HttpContext.SignInAsync(
            DemoLoginDefaults.AuthenticationScheme,
            DemoLoginGate.CreatePrincipal(account),
            new AuthenticationProperties { IsPersistent = false, ExpiresUtc = gate.SessionEnd(), AllowRefresh = true }).ConfigureAwait(false);
        logger.LogInformation("Demo login succeeded for {Username} from {ClientIp}", account.PrincipalName, HttpContext.Connection.RemoteIpAddress?.ToString());

        return LocalRedirect(Url.IsLocalUrl(ReturnUrl) && !ReturnUrl!.StartsWith(DemoLoginDefaults.LoginPath, StringComparison.OrdinalIgnoreCase) ? ReturnUrl : "/");
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        if (!gate.IsDemoHost(Request))
        {
            return NotFound();
        }

        using var scope = logger.BeginOperation("Identity", "DemoLogout");
        if (User.IsDemoLogin())
        {
            logger.LogInformation("Demo user {Username} signed out", User.Identity!.Name);
        }

        await HttpContext.SignOutAsync(DemoLoginDefaults.AuthenticationScheme).ConfigureAwait(false);
        return RedirectToPage();
    }

    private static string Truncate(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        return text.Length <= MaxLoggedUsernameLength ? text : text[..MaxLoggedUsernameLength];
    }

    public sealed class LoginInput
    {
        [Required]
        [StringLength(64)]
        [Display(Name = "Username")]
        public string? Username { get; set; }

        [Required]
        [StringLength(256)]
        [DataType(DataType.Password)]
        [Display(Name = "Password")]
        public string? Password { get; set; }
    }
}
