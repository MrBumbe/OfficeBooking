using System.Text;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.Extensions.Options;

namespace OfficeBooking.Web.Security;

/// <summary>
/// Request-level hardening from the pentest (T36i): only the HTTP methods the app uses, no NUL characters in the URL,
/// and a static last-resort error page when the friendly error page itself fails.
/// </summary>
public static class RequestHardening
{
    /// <summary>The only methods the app serves (pages, forms, JSON lookups). Anything else → 405 (PT-004).</summary>
    public static readonly string[] AllowedMethods = [HttpMethods.Get, HttpMethods.Head, HttpMethods.Post];

    /// <summary>
    /// Body of the last-resort error page: static, no database, no layout, no scripts. Shown only when the friendly
    /// <c>/Error</c> page could not be rendered either (e.g. the database is down – PT-002).
    /// </summary>
    public const string FallbackErrorHtml =
        "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Something went wrong</title></head>" +
        "<body><h1>Something went wrong</h1><p>The server could not complete your request. Please try again in a moment.</p>" +
        "<p>Correlation id: <code>{0}</code></p></body></html>";

    /// <summary>
    /// <c>405 Method Not Allowed</c> (with <c>Allow</c>) for every method other than GET, HEAD and POST – before
    /// authentication and the status code pages, so <c>OPTIONS</c>/<c>TRACE</c>/<c>PUT</c>/... never reach a page.
    /// </summary>
    public static IApplicationBuilder UseAllowedMethodsOnly(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var allow = string.Join(", ", AllowedMethods);
        return app.Use((context, next) =>
        {
            if (Array.Exists(AllowedMethods, m => HttpMethods.Equals(m, context.Request.Method)))
            {
                return next(context);
            }

            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            context.Response.Headers.Allow = allow;
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// <c>400</c> for a URL with a NUL character (<c>%00</c>) in the path or query (PT-011): PostgreSQL cannot store or
    /// compare NUL in text, so a search for it would end in a 500. Register after the status code pages (friendly
    /// "request not valid" page); the re-executed status page itself is not checked again.
    /// </summary>
    public static IApplicationBuilder UseNoNulInUrl(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use((context, next) =>
        {
            if (context.Features.Get<IStatusCodeReExecuteFeature>() is null && HasNul(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return Task.CompletedTask;
            }

            return next(context);
        });
    }

    internal static bool HasNul(HttpRequest request)
    {
        if (request.Path.HasValue && request.Path.Value.Contains('\0', StringComparison.Ordinal))
        {
            return true;
        }

        // The raw query is still percent-encoded; decoded values are checked too (form of encoding does not matter).
        var raw = request.QueryString.Value;
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        if (raw.Contains("%00", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var (key, values) in request.Query)
        {
            if (key.Contains('\0', StringComparison.Ordinal) || values.Any(v => v?.Contains('\0', StringComparison.Ordinal) == true))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Outside Development, outermost around the exception handler: if rendering the friendly error page fails as well
    /// (it authenticates again, which needs the database), answer with a static 500 page instead of an empty response
    /// (PT-002). The original exception and the handler failure are already logged by the exception handler.
    /// </summary>
    public static IApplicationBuilder UseFallbackErrorPage(this IApplicationBuilder app, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.IsDevelopment())
        {
            return app;
        }

        return app.Use(async (context, next) =>
        {
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (Exception) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
            {
                await WriteFallbackErrorAsync(context).ConfigureAwait(false);
            }
        });
    }

    private static Task WriteFallbackErrorAsync(HttpContext context)
    {
        var response = context.Response;
        response.Clear(); // headers of the failed attempt; the security headers are added again when the response starts
        response.StatusCode = StatusCodes.Status500InternalServerError;
        response.ContentType = "text/html; charset=utf-8";
        response.Headers.CacheControl = "no-store";

        // The HSTS middleware sits inside the exception handler and was skipped; keep its header on this page too.
        var hsts = context.RequestServices.GetService<IOptions<HstsOptions>>()?.Value;
        if (hsts is not null && context.Request.IsHttps && !IsExcludedHost(hsts, context.Request.Host.Host))
        {
            response.Headers.StrictTransportSecurity = $"max-age={(long)hsts.MaxAge.TotalSeconds}";
        }

        var correlationId = System.Net.WebUtility.HtmlEncode(context.TraceIdentifier);
        var html = string.Format(System.Globalization.CultureInfo.InvariantCulture, FallbackErrorHtml, correlationId);
        return response.WriteAsync(html, Encoding.UTF8, context.RequestAborted);
    }

    private static bool IsExcludedHost(HstsOptions options, string host) =>
        options.ExcludedHosts.Any(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase));
}
