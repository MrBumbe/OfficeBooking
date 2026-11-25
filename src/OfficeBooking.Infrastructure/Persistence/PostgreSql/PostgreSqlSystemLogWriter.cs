using Npgsql;
using NpgsqlTypes;
using OfficeBooking.Domain.Logging;
using OfficeBooking.Infrastructure.Logging;

namespace OfficeBooking.Infrastructure.Persistence.PostgreSql;

/// <summary>
/// Writes log batches to <c>system_logs</c> with a binary <c>COPY</c> (one round trip per batch). Uses its own data source
/// without a logger factory, so Npgsql never logs back into the sink.
/// </summary>
internal sealed class PostgreSqlSystemLogWriter(string connectionString) : ISystemLogWriter
{
    private const string CopyCommand =
        "COPY system_logs (timestamp, level, message, message_template, module, action, username, site_id, " +
        "exception, stack_trace, correlation_id, request_path, properties) FROM STDIN (FORMAT BINARY)";

    private readonly NpgsqlDataSource _dataSource = NpgsqlDataSource.Create(connectionString);

    public async Task WriteAsync(IReadOnlyList<SystemLog> batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Count == 0)
        {
            return;
        }

        var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var importer = await connection.BeginBinaryImportAsync(CopyCommand, cancellationToken).ConfigureAwait(false);
            await using (importer.ConfigureAwait(false))
            {
                foreach (var log in batch)
                {
                    await importer.StartRowAsync(cancellationToken).ConfigureAwait(false);
                    await importer.WriteAsync(log.Timestamp, NpgsqlDbType.TimestampTz, cancellationToken).ConfigureAwait(false);
                    await importer.WriteAsync(log.Level, NpgsqlDbType.Varchar, cancellationToken).ConfigureAwait(false);
                    await importer.WriteAsync(log.Message, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                    await WriteNullableAsync(importer, log.MessageTemplate, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                    await WriteNullableAsync(importer, log.Module, NpgsqlDbType.Varchar, cancellationToken).ConfigureAwait(false);
                    await WriteNullableAsync(importer, log.Action, NpgsqlDbType.Varchar, cancellationToken).ConfigureAwait(false);
                    await WriteNullableAsync(importer, log.Username, NpgsqlDbType.Varchar, cancellationToken).ConfigureAwait(false);
                    if (log.SiteId is { } siteId)
                    {
                        await importer.WriteAsync(siteId, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await importer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await WriteNullableAsync(importer, log.Exception, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                    await WriteNullableAsync(importer, log.StackTrace, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                    await WriteNullableAsync(importer, log.CorrelationId, NpgsqlDbType.Varchar, cancellationToken).ConfigureAwait(false);
                    await WriteNullableAsync(importer, log.RequestPath, NpgsqlDbType.Varchar, cancellationToken).ConfigureAwait(false);
                    await WriteNullableAsync(importer, log.Properties, NpgsqlDbType.Jsonb, cancellationToken).ConfigureAwait(false);
                }

                await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private static Task WriteNullableAsync(NpgsqlBinaryImporter importer, string? value, NpgsqlDbType type, CancellationToken cancellationToken) =>
        value is null ? importer.WriteNullAsync(cancellationToken) : importer.WriteAsync(value, type, cancellationToken);
}
