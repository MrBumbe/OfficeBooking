using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace OfficeBooking.Infrastructure.Persistence;

/// <summary>EF Core logging conventions (provider-neutral, ADR-026).</summary>
internal static class DbContextLogging
{
    /// <summary>
    /// EF logs every failed command / save / query at Error <b>before</b> the exception reaches the caller – also for
    /// failures the application expects and handles (booking overlap 23P01, unique races during provisioning, the
    /// migrations-history probe on an empty database). Those events are downgraded to Debug; the exception itself is
    /// logged once where it is handled, or at Error with stack trace by the global exception handler. The same for a
    /// connection that cannot be opened or is cancelled (e.g. a background job while the host shuts down) and for a
    /// failed transaction operation.
    /// </summary>
    public static DbContextOptionsBuilder ConfigureAppLogging(this DbContextOptionsBuilder options) =>
        options.ConfigureWarnings(w => w.Log(
            (RelationalEventId.CommandError, LogLevel.Debug),
            (RelationalEventId.ConnectionError, LogLevel.Debug),
            (RelationalEventId.TransactionError, LogLevel.Debug),
            (CoreEventId.SaveChangesFailed, LogLevel.Debug),
            (CoreEventId.QueryIterationFailed, LogLevel.Debug)));
}
