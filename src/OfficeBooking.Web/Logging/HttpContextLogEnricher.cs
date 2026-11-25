using Microsoft.AspNetCore.Diagnostics;
using OfficeBooking.Application.Common.Logging;
using Serilog.Core;
using Serilog.Events;

namespace OfficeBooking.Web.Logging;

/// <summary>
/// Adds <see cref="LogProperties.CorrelationId"/> (<see cref="HttpContext.TraceIdentifier"/> – the reference shown on the
/// error page), <see cref="LogProperties.RequestPath"/> (the original path, also during error/status page re-execution) and <see cref="LogProperties.Username"/> to every event logged
/// while a request is running. Read at emit time, so it also works for events logged by outer middleware (exception
/// handler) after inner logging scopes are gone. Values set explicitly by the caller win.
/// </summary>
public sealed class HttpContextLogEnricher(IHttpContextAccessor httpContextAccessor) : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        var context = httpContextAccessor.HttpContext;
        if (context is null)
        {
            return;
        }

        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(LogProperties.CorrelationId, context.TraceIdentifier));
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(LogProperties.RequestPath, OriginalPath(context)));

        if (context.User.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name })
        {
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(LogProperties.Username, name));
        }
    }

    /// <summary>The path the client requested, also while /Error or /status/{code} is re-executed.</summary>
    private static string? OriginalPath(HttpContext context) =>
        context.Features.Get<IExceptionHandlerPathFeature>()?.Path
        ?? context.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalPath
        ?? context.Request.Path.Value;
}
