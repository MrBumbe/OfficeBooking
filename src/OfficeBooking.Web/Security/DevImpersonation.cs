using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Users;

namespace OfficeBooking.Web.Security;

/// <summary>Names used by development impersonation (ADR-012).</summary>
public static class DevImpersonationDefaults
{
    public const string AuthenticationScheme = "DevImpersonation";

    /// <summary>Cookie set by the user switcher (<c>/Dev/Impersonate</c>).</summary>
    public const string CookieName = "ob.dev-impersonate";

    /// <summary>Request header for automated tests (takes precedence over the cookie).</summary>
    public const string HeaderName = "X-Dev-Impersonate";
}

/// <summary>Settings for development impersonation (section <c>DevImpersonation</c>).</summary>
public sealed class DevImpersonationOptions
{
    public const string SectionName = "DevImpersonation";

    /// <summary>Allowed only in Development/Testing – startup fails elsewhere (SECURITY.md §2).</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// <c>DOMAIN\name</c> used when no user is chosen. Empty = fall back to real Windows authentication
    /// until a user is picked in the switcher.
    /// </summary>
    public string? DefaultUser { get; set; }

    /// <summary>The impersonated username requested by this request (header, cookie, default), if any.</summary>
    public string? GetRequestedUser(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!Enabled)
        {
            return null;
        }

        var header = context.Request.Headers[DevImpersonationDefaults.HeaderName].ToString();
        if (!string.IsNullOrWhiteSpace(header))
        {
            return header.Trim();
        }

        var cookie = context.Request.Cookies[DevImpersonationDefaults.CookieName];
        return !string.IsNullOrWhiteSpace(cookie) ? cookie.Trim() : (string.IsNullOrWhiteSpace(DefaultUser) ? null : DefaultUser.Trim());
    }
}

/// <summary>
/// Authenticates the request as an existing user from the database chosen by <see cref="DevImpersonationOptions"/>.
/// Registered only in Development/Testing with <c>DevImpersonation:Enabled=true</c>; the resulting principal looks
/// like a Windows principal (name + primary SID), so provisioning and roles work exactly as for real users.
/// </summary>
public sealed class DevImpersonationAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptions<DevImpersonationOptions> impersonation,
    IUserQueries users) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var requested = impersonation.Value.GetRequestedUser(Context);
        if (requested is null)
        {
            return AuthenticateResult.NoResult();
        }

        UserIdentitySummary? user;
        try
        {
            user = await users.FindByUsernameAsync(requested, Context.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && AnonymousEndpoint.IsCurrent(Context))
        {
            Logger.LogWarning(ex, "Impersonated user {Username} could not be loaded on anonymous endpoint", requested);
            return AuthenticateResult.NoResult();
        }

        if (user is null)
        {
            Logger.LogWarning("Impersonation requested for unknown user {Username}", requested);
            return AuthenticateResult.Fail("Unknown impersonation user.");
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, user.DomainUsername), new Claim(ClaimTypes.PrimarySid, user.ObjectSid)],
            DevImpersonationDefaults.AuthenticationScheme);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}
