using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Users;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Dev;

/// <summary>
/// User switcher for development impersonation (ADR-012). 404 unless the environment is Development/Testing and
/// <c>DevImpersonation:Enabled=true</c>. Anonymous so a user can be picked even when Windows sign-in is unavailable.
/// </summary>
[AllowAnonymous]
public class ImpersonateModel(IWebHostEnvironment environment, IOptions<DevImpersonationOptions> options, IUserQueries users) : PageModel
{
    private const int MaxUsers = 200;

    public IReadOnlyList<UserIdentitySummary> Users { get; private set; } = [];

    public string? CurrentUser { get; private set; }

    public string? DefaultUser => string.IsNullOrWhiteSpace(options.Value.DefaultUser) ? null : options.Value.DefaultUser;

    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!options.Value.Enabled || !AuthenticationSetup.IsDevelopmentOrTesting(environment))
        {
            context.Result = NotFound();
        }
    }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        CurrentUser = User.IsImpersonated() ? User.Identity?.Name : null;
        Users = await users.ListActiveAsync(MaxUsers, cancellationToken);
    }

    public async Task<IActionResult> OnPostSelectAsync(string? username, CancellationToken cancellationToken)
    {
        var user = string.IsNullOrWhiteSpace(username) ? null : await users.FindByUsernameAsync(username, cancellationToken);
        if (user is not { IsActive: true })
        {
            TempData.AddStatusMessage(StatusLevel.Danger, "Unknown or inactive user.");
            return RedirectToPage();
        }

        Response.Cookies.Append(DevImpersonationDefaults.CookieName, user.DomainUsername, new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = SameSiteMode.Lax,
            Secure = Request.IsHttps,
        });
        TempData.AddStatusMessage(StatusLevel.Warning, $"Now acting as {user.DisplayName} ({user.DomainUsername}).");
        return RedirectToPage("/Index");
    }

    public IActionResult OnPostClear()
    {
        Response.Cookies.Delete(DevImpersonationDefaults.CookieName);
        TempData.AddStatusMessage(StatusLevel.Info, DefaultUser is null
            ? "Impersonation stopped – signed in with your Windows account."
            : $"Impersonation reset to the default user {DefaultUser}.");
        return RedirectToPage("/Index");
    }
}
