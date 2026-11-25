using OfficeBooking.Application.Common.Logging;

namespace OfficeBooking.Web.Logging;

/// <summary><see cref="ICorrelationContext"/> for web requests: <see cref="HttpContext.TraceIdentifier"/> (as in the logs).</summary>
public sealed class HttpContextCorrelationContext(IHttpContextAccessor accessor) : ICorrelationContext
{
    public string? CorrelationId => accessor.HttpContext?.TraceIdentifier;
}
