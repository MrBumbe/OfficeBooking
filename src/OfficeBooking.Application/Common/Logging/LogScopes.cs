using Microsoft.Extensions.Logging;

namespace OfficeBooking.Application.Common.Logging;

/// <summary>
/// Names of the structured log properties that the <c>system_logs</c> table stores in dedicated columns
/// (ARCHITECTURE §6). Everything else ends up in the <c>properties</c> JSON column.
/// </summary>
public static class LogProperties
{
    /// <summary>Request correlation id (<c>HttpContext.TraceIdentifier</c>) – shown on the error page.</summary>
    public const string CorrelationId = "CorrelationId";

    /// <summary>Signed-in user as <c>DOMAIN\name</c>.</summary>
    public const string Username = "Username";

    /// <summary>Site the operation concerns (Guid). Set by the service through <see cref="LogScopes.BeginOperation"/>.</summary>
    public const string SiteId = "SiteId";

    /// <summary>Functional area, e.g. <c>Booking</c>, <c>Identity</c>, <c>Admin</c>.</summary>
    public const string Module = "Module";

    /// <summary>Operation within the module, e.g. <c>CreateBooking</c>.</summary>
    public const string Action = "Action";

    public const string RequestPath = "RequestPath";
}

/// <summary>Logging scope helpers so every service tags its log events the same way.</summary>
public static class LogScopes
{
    /// <summary>
    /// Starts a scope that adds <see cref="LogProperties.Module"/>, <see cref="LogProperties.Action"/> and optionally
    /// <see cref="LogProperties.SiteId"/> to every event logged inside it. Dispose it at the end of the operation.
    /// </summary>
    public static IDisposable? BeginOperation(this ILogger logger, string module, string action, Guid? siteId = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        var state = new Dictionary<string, object>(3)
        {
            [LogProperties.Module] = module,
            [LogProperties.Action] = action,
        };
        if (siteId is { } id)
        {
            state[LogProperties.SiteId] = id;
        }

        return logger.BeginScope(state);
    }
}
