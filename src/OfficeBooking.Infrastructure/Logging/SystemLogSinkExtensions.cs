using Microsoft.Extensions.Configuration;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Infrastructure.Persistence.PostgreSql;
using Serilog;
using Serilog.Configuration;
using Serilog.Core;
using Serilog.Events;

namespace OfficeBooking.Infrastructure.Logging;

/// <summary>Adds the <c>system_logs</c> database sink to a Serilog configuration (called from the composition root).</summary>
public static class SystemLogSinkExtensions
{
    /// <summary>Source context of Serilog's per-request summary events (<c>UseSerilogRequestLogging</c>).</summary>
    public const string RequestLoggingSource = "Serilog.AspNetCore.RequestLoggingMiddleware";

    /// <summary>
    /// Writes events to <c>system_logs</c> as configured in <see cref="SystemLogOptions"/>; does nothing when
    /// <c>SystemLogs:Enabled</c> is false. The writer is chosen by <c>Database:Provider</c> (only PostgreSQL, ADR-019).
    /// </summary>
    public static LoggerConfiguration SystemLogDatabase(this LoggerSinkConfiguration sinkConfiguration, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(sinkConfiguration);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetSection(SystemLogOptions.SectionName).Get<SystemLogOptions>() ?? new SystemLogOptions();
        var connectionString = configuration.GetConnectionString(DependencyInjection.ConnectionStringName);
        if (!options.Enabled || string.IsNullOrWhiteSpace(connectionString))
        {
            // A missing connection string fails startup in AddInfrastructure with a clear message.
            return sinkConfiguration.Sink(new NullSink());
        }

        var databaseOptions = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new DatabaseOptions();
        if (!string.Equals(databaseOptions.Provider, DatabaseProviders.PostgreSql, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"No system log writer for database provider '{databaseOptions.Provider}' (ADR-019).");
        }

        var sink = new SystemLogSink(new PostgreSqlSystemLogWriter(connectionString));
        var batching = new BatchingOptions
        {
            BatchSizeLimit = options.BatchSizeLimit,
            BufferingTimeLimit = options.Period,
            QueueLimit = options.QueueLimit,
            RetryTimeLimit = options.RetryTimeLimit,
            EagerlyEmitFirstEvent = true,
        };
        var requestLogMinimum = options.RequestLogMinimumLevel;

        return sinkConfiguration.Logger(sub => sub
            .Filter.ByExcluding(e => e.Level < requestLogMinimum && IsRequestSummary(e))
            .WriteTo.Sink(sink, batching, options.MinimumLevel));
    }

    private static bool IsRequestSummary(LogEvent logEvent) =>
        logEvent.Properties.TryGetValue(Constants.SourceContextPropertyName, out var source)
        && source is ScalarValue { Value: RequestLoggingSource };

    private sealed class NullSink : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
        }
    }
}
