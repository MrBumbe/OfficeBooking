namespace OfficeBooking.Application.Common.Logging;

/// <summary>
/// Correlation id of the current operation – the same value that the log events carry in
/// <see cref="LogProperties.CorrelationId"/> (web requests: <c>HttpContext.TraceIdentifier</c>, shown on the error page).
/// Stored with audit entries so the audit viewer can link to the related log entries.
/// </summary>
public interface ICorrelationContext
{
    /// <summary>The correlation id, or <c>null</c> outside a request (startup, background jobs).</summary>
    string? CorrelationId { get; }
}
