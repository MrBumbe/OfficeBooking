using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace OfficeBooking.Web.Security;

/// <summary>
/// HTTP hardening (T22, ADR-057): security headers on every response, HSTS settings, antiforgery cookie flags and no
/// <c>Server</c> header from Kestrel. IIS removes its own <c>Server</c> / <c>X-Powered-By</c> headers via web.config.
/// </summary>
public static class SecurityHeaders
{
    /// <summary>
    /// Content Security Policy of the app's pages: everything from the app's own origin only – no inline scripts, no
    /// inline styles (positions on the floor plan and meter widths are set by site.js from <c>data-ob-style</c>, which
    /// uses the CSSOM and is allowed), no plugins, no framing. <c>data:</c> images: Bootstrap's CSS icons (select arrow,
    /// check marks, close button).
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self'; " +
        "img-src 'self' data:; " +
        "font-src 'self'; " +
        "connect-src 'self'; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "form-action 'self'; " +
        "frame-ancestors 'none'";

    /// <summary>Browser features the app never uses are switched off for the page and anything it could embed.</summary>
    public const string PermissionsPolicy =
        "camera=(), microphone=(), geolocation=(), payment=(), usb=(), serial=(), hid=(), bluetooth=(), " +
        "accelerometer=(), gyroscope=(), magnetometer=(), display-capture=(), fullscreen=(self)";

    /// <summary>HSTS max-age (production). No <c>includeSubDomains</c>: other intranet hosts may still use plain HTTP.</summary>
    public static readonly TimeSpan HstsMaxAge = TimeSpan.FromDays(365);

    private static readonly (string Name, string Value)[] Headers =
    [
        (HeaderNames.ContentSecurityPolicy, ContentSecurityPolicy),
        (HeaderNames.XContentTypeOptions, "nosniff"),
        (HeaderNames.XFrameOptions, "DENY"),
        ("Referrer-Policy", "strict-origin-when-cross-origin"),
        ("Permissions-Policy", PermissionsPolicy),
        ("Cross-Origin-Opener-Policy", "same-origin"),
        ("Cross-Origin-Resource-Policy", "same-origin"),
    ];

    /// <summary>
    /// Kestrel without <c>Server</c> header, HSTS max-age, antiforgery cookie only over HTTPS (Development: as the
    /// request, so the plain-HTTP launch profile keeps working).
    /// </summary>
    public static IServiceCollection AddHttpHardening(this IServiceCollection services, IWebHostBuilder webHost, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(webHost);
        ArgumentNullException.ThrowIfNull(environment);

        webHost.ConfigureKestrel(o => o.AddServerHeader = false);
        services.Configure<HstsOptions>(o =>
        {
            o.MaxAge = HstsMaxAge;
            o.IncludeSubDomains = false;
            o.Preload = false;
        });
        // The antiforgery cookie must never travel over plain HTTP (found in T17c). With Always, antiforgery refuses
        // plain-HTTP requests altogether – fine for IIS (HTTPS only) and the demo tunnel (forwarded HTTPS scheme).
        services.Configure<AntiforgeryOptions>(o =>
        {
            o.Cookie.SecurePolicy = environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            o.Cookie.HttpOnly = true;
            // Antiforgery would add "X-Frame-Options: SAMEORIGIN" to form pages; UseSecurityHeaders sends DENY everywhere.
            o.SuppressXFrameOptionsHeader = true;
            o.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict;
        });
        // TempData (status messages after a redirect) – same rules as the antiforgery cookie (PT-001).
        services.Configure<CookieTempDataProviderOptions>(o =>
        {
            o.Cookie.SecurePolicy = environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict;
        });
        return services;
    }

    /// <summary>
    /// Adds the security headers to every response when it starts – also to error pages re-executed by the exception
    /// handler (which clears headers set earlier). A header an endpoint has set itself is kept (e.g. the stricter
    /// sandbox CSP of floor plan images). Responses without their own <c>Cache-Control</c> get <c>no-store</c> (PT-023):
    /// pages carry personal booking data and must not stay in shared or back/forward caches; static assets, images and
    /// the logo set their own caching.
    /// </summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use((context, next) =>
        {
            var response = context.Response;
            response.OnStarting(() =>
            {
                foreach (var (name, value) in Headers)
                {
                    response.Headers.TryAdd(name, value);
                }

                response.Headers.TryAdd(HeaderNames.CacheControl, "no-store");

                return Task.CompletedTask;
            });
            return next(context);
        });
    }
}
