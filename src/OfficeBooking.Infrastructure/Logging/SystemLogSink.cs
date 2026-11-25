using OfficeBooking.Domain.Logging;
using Serilog.Core;
using Serilog.Events;

namespace OfficeBooking.Infrastructure.Logging;

/// <summary>
/// Writes a batch of <see cref="SystemLog"/> rows to the database. One implementation per provider (ADR-019 §7) –
/// it must not log through Serilog itself (the sink would feed on its own events).
/// </summary>
internal interface ISystemLogWriter : IAsyncDisposable
{
    Task WriteAsync(IReadOnlyList<SystemLog> batch, CancellationToken cancellationToken);
}

/// <summary>
/// Batched Serilog sink for <c>system_logs</c> (ADR-009). Serilog's batching wrapper buffers events, retries failed batches
/// with back-off (<see cref="SystemLogOptions.RetryTimeLimit"/>) and reports failures to <c>SelfLog</c>, so a database
/// outage never breaks the request that logged.
/// </summary>
internal sealed class SystemLogSink(ISystemLogWriter writer) : IBatchedLogEventSink, IDisposable
{
    public Task EmitBatchAsync(IReadOnlyCollection<LogEvent> batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var rows = batch.Select(SystemLogEventMapper.Map).ToList();
        return writer.WriteAsync(rows, CancellationToken.None);
    }

    public Task OnEmptyBatchAsync() => Task.CompletedTask;

    public void Dispose() => writer.DisposeAsync().AsTask().GetAwaiter().GetResult();
}
