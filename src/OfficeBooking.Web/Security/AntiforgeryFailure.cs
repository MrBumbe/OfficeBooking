using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Core.Infrastructure;
using Microsoft.AspNetCore.Mvc.Filters;

namespace OfficeBooking.Web.Security;

/// <summary>
/// Tells apart why a form post failed the antiforgery check, so the status page can say something useful (T36i):
/// <list type="bullet">
/// <item>The form was read but the token did not match → "page expired – reload" (PT-009). Typical cause: the form was
/// opened before the user's roles or site access changed (tokens are bound to the signed-in identity).</item>
/// <item>The form could not be read at all and the body is larger than the page accepts → <c>413</c> "too large"
/// (PT-012). Other unreadable forms (e.g. NUL characters) stay a plain <c>400</c>.</item>
/// </list>
/// The check itself is unchanged – the request is rejected in every case.
/// </summary>
public sealed class AntiforgeryFailureMarker : IAlwaysRunResultFilter
{
    private const string ItemKey = "OfficeBooking.AntiforgeryFailed";

    /// <summary>The antiforgery token of a readable form was rejected (expired page, identity changed).</summary>
    public static bool HasFailed(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items.ContainsKey(ItemKey);
    }

    public void OnResultExecuting(ResultExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Result is not IAntiforgeryValidationFailedResult)
        {
            return;
        }

        var http = context.HttpContext;
        var formUnreadable = http.Request.HasFormContentType && http.Features.Get<IFormFeature>()?.Form is null;
        if (!formUnreadable)
        {
            http.Items[ItemKey] = true;
        }
        else if (http.Request.ContentLength is { } length
                 && http.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize is { } limit
                 && length > limit)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
        }
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}
