using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using OfficeBooking.Application.Common.Logging;

namespace OfficeBooking.Web.Logging;

/// <summary>
/// Global handler for unhandled exceptions (outside Development): logs them once at Error with the exception (stack trace)
/// and the request context. API / JSON callers get a <see cref="ProblemDetails"/> body with the correlation id; everybody
/// else is re-executed to the friendly <c>/Error</c> page (ARCHITECTURE §6). Exception details never reach the client.
/// </summary>
public sealed class UnhandledExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<UnhandledExceptionHandler> logger) : IExceptionHandler
{
    public const string Module = "Web";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);

        // The middleware has already switched Path to /Error and cleared the endpoint – use the original values.
        var original = httpContext.Features.Get<IExceptionHandlerPathFeature>();
        var path = original?.Path ?? httpContext.Request.Path.Value;
        var action = original?.Endpoint?.DisplayName ?? path ?? "Request";
        using (logger.BeginOperation(Module, action))
        {
            logger.LogError(exception, "Unhandled exception while processing {RequestMethod} {Path}", httpContext.Request.Method, path);
        }

        if (!WantsJson(httpContext.Request))
        {
            return false; // ExceptionHandlingPath (/Error) renders the friendly page.
        }

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Title = "An unexpected error occurred.",
            Detail = "Please try again later. If the problem persists, contact support and quote the correlation id.",
        };
        problem.Extensions["correlationId"] = httpContext.TraceIdentifier;

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        }).ConfigureAwait(false);
    }

    /// <summary><c>/api/*</c> or a request that accepts JSON but not HTML.</summary>
    internal static bool WantsJson(HttpRequest request)
    {
        if (request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var accept = request.Headers.Accept.ToString();
        return accept.Contains("json", StringComparison.OrdinalIgnoreCase)
            && !accept.Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }
}
