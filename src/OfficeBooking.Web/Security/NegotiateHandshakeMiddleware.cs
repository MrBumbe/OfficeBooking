using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Net.Http.Headers;

namespace OfficeBooking.Web.Security;

/// <summary>
/// Keeps the friendly status pages out of a Negotiate (NTLM/Kerberos) handshake. An intermediate <c>401</c> carrying a
/// continuation token (<c>WWW-Authenticate: Negotiate &lt;token&gt;</c>) must reach the browser untouched; re-executing the
/// pipeline for <c>/status/401</c> would authenticate against the half-finished connection context and fail.
/// The initial bare challenge (<c>WWW-Authenticate: Negotiate</c>) still gets the friendly "Sign-in required" page.
/// Must be registered directly after <c>UseStatusCodePagesWithReExecute</c>.
/// </summary>
public sealed class NegotiateHandshakeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        await next(context).ConfigureAwait(false);

        if (context.Response.StatusCode == StatusCodes.Status401Unauthorized
            && context.Response.Headers[HeaderNames.WWWAuthenticate].Any(IsContinuation)
            && context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
        {
            statusCodePages.Enabled = false;
        }
    }

    private static bool IsContinuation(string? value) =>
        value is not null
        && value.StartsWith("Negotiate ", StringComparison.OrdinalIgnoreCase)
        && value.Length > "Negotiate ".Length;
}
