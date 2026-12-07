using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Users;

namespace OfficeBooking.Web.Security;

/// <summary>Authentication (Windows / dev impersonation), user provisioning and the fallback authorization policy.</summary>
public static class AuthenticationSetup
{
    /// <summary>Policy scheme that picks Negotiate or DevImpersonation per request.</summary>
    public const string SelectorScheme = "OfficeBooking";

    /// <summary>Authenticated <b>and</b> provisioned, active user. Used as the fallback policy for every endpoint.</summary>
    public const string ProvisionedUserPolicy = "ProvisionedUser";

    public static IServiceCollection AddAppAuthentication(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var impersonation = configuration.GetSection(DevImpersonationOptions.SectionName).Get<DevImpersonationOptions>() ?? new DevImpersonationOptions();
        if (impersonation.Enabled && !IsDevelopmentOrTesting(environment))
        {
            // SECURITY.md §2 / ADR-012: never start with impersonation outside Development/Testing.
            throw new InvalidOperationException(
                $"'{DevImpersonationOptions.SectionName}:Enabled' is true in environment '{environment.EnvironmentName}'. " +
                "Development impersonation is only allowed in Development or Testing.");
        }

        services.AddOptions<DevImpersonationOptions>().Bind(configuration.GetSection(DevImpersonationOptions.SectionName));
        services.AddOptions<UserIdentityOptions>().Bind(configuration.GetSection(UserIdentityOptions.SectionName));
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddScoped<ICurrentActor, HttpContextCurrentActor>();
        services.AddTransient<IClaimsTransformation, UserProvisioningClaimsTransformation>();
        services.AddSingleton<UserAccessCache>();
        services.AddSingleton<IUserAccessCache>(sp => sp.GetRequiredService<UserAccessCache>());

        // Demo tunnel's own anonymous-only site (ADR-069, T36h): no Windows authentication in this process at all.
        var dedicatedDemoSite = configuration.GetValue<bool>(DemoLoginOptions.DedicatedSiteKey);

        var authentication = services.AddAuthentication(SelectorScheme)
            .AddPolicyScheme(SelectorScheme, "Windows, demo login or development impersonation", o =>
            {
                // Demo host (ADR-044): cookie login only – never a Negotiate challenge or impersonation there.
                o.ForwardDefaultSelector = context =>
                    dedicatedDemoSite || context.RequestServices.GetService<DemoLoginGate>()?.IsDemoHost(context.Request) == true
                        ? DemoLoginDefaults.AuthenticationScheme
                        : impersonation.GetRequestedUser(context) is not null
                            ? DevImpersonationDefaults.AuthenticationScheme
                            : NegotiateDefaults.AuthenticationScheme;
            });

        if (!dedicatedDemoSite)
        {
            // Kestrel: Negotiate (Kerberos/NTLM). In IIS it forwards to the server's Windows Authentication.
            authentication.AddNegotiate(o => o.Events = new NegotiateEvents
            {
                // A malformed client token is a bad request, not a server error (PT-016): 400 without a stack trace, and
                // the connection is closed so the broken handshake state cannot affect the next request on it.
                OnAuthenticationFailed = context =>
                {
                    context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                        .CreateLogger(typeof(AuthenticationSetup))
                        .LogWarning("Negotiate authentication failed: {Reason}", context.Exception.Message);
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    context.Response.Headers.Connection = "close";
                    context.HandleResponse();
                    return Task.CompletedTask;
                },
            });
        }

        if (impersonation.Enabled)
        {
            authentication.AddScheme<AuthenticationSchemeOptions, DevImpersonationAuthenticationHandler>(
                DevImpersonationDefaults.AuthenticationScheme, "Development impersonation", null);
        }

        services.AddAuthorizationBuilder()
            .AddPolicy(ProvisionedUserPolicy, p => p.RequireAuthenticatedUser().RequireClaim(AppClaimTypes.UserId))
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim(AppClaimTypes.UserId).Build());

        return services;
    }

    public static bool IsDevelopmentOrTesting(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsDevelopment() || environment.IsEnvironment("Testing");
    }
}
