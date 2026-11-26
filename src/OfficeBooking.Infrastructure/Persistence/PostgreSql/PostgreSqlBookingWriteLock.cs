using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OfficeBooking.Application.Common.Persistence;

namespace OfficeBooking.Infrastructure.Persistence.PostgreSql;

/// <summary>
/// <see cref="IBookingWriteLock"/> with PostgreSQL transaction-level advisory locks
/// (<c>pg_advisory_xact_lock(class, key)</c>): released automatically on commit or rollback, so a crashed request can
/// never leave one behind.
/// </summary>
internal sealed class PostgreSqlBookingWriteLock(AppDbContext db) : IBookingWriteLock
{
    /// <summary>First half of the two-part lock key: separates booking locks from any other advisory lock.</summary>
    internal const int LockClass = 0x0B_B00C; // "OB booking"

    public async Task<IBookingWriteScope> AcquireAsync(IReadOnlyCollection<Guid> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Fixed order → two requests locking the same desk and user never wait on each other crosswise.
            foreach (var key in keys.Select(KeyOf).Distinct().Order())
            {
                await db.Database
                    .ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockClass}, {key})", cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new Scope(transaction);
    }

    /// <summary>32-bit lock key of an id (hash collisions only make unrelated writes wait for each other briefly).</summary>
    internal static int KeyOf(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes);
        var hash = 0;
        for (var i = 0; i < 16; i += 4)
        {
            hash ^= BitConverter.ToInt32(bytes[i..(i + 4)]);
        }

        return hash;
    }

    private sealed class Scope(IDbContextTransaction transaction) : IBookingWriteScope
    {
        public Task CommitAsync(CancellationToken cancellationToken = default) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
