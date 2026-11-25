using Serilog.Events;

namespace OfficeBooking.Infrastructure.Logging;

/// <summary>Configuration section <c>SystemLogs</c>: the batched database sink writing to <c>system_logs</c> (ADR-009, ADR-026).</summary>
public sealed class SystemLogOptions
{
    public const string SectionName = "SystemLogs";

    /// <summary>Write log events to the database. Console/file sinks are configured separately (section <c>Serilog</c>).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Lowest level stored in the database (the global <c>Serilog:MinimumLevel</c> filters first).</summary>
    public LogEventLevel MinimumLevel { get; set; } = LogEventLevel.Information;

    /// <summary>
    /// Lowest level of the per-request summary events ("HTTP GET / responded 200") stored in the database. Default
    /// <see cref="LogEventLevel.Warning"/>: normal requests go to the file only, server errors also to the database.
    /// </summary>
    public LogEventLevel RequestLogMinimumLevel { get; set; } = LogEventLevel.Warning;

    /// <summary>Maximum events per database round trip.</summary>
    public int BatchSizeLimit { get; set; } = 200;

    /// <summary>How long events are buffered before a batch is written.</summary>
    public TimeSpan Period { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Events kept in memory while the database is unreachable; older events beyond this are dropped.</summary>
    public int QueueLimit { get; set; } = 10_000;

    /// <summary>How long a failed batch is retried (with back-off) before it is dropped.</summary>
    public TimeSpan RetryTimeLimit { get; set; } = TimeSpan.FromMinutes(10);
}
