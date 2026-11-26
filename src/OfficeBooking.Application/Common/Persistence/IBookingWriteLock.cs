namespace OfficeBooking.Application.Common.Persistence;

/// <summary>
/// Serializes booking writes that could overlap (ADR-033 amendment, T15). Concurrent inserts of conflicting rows make the
/// exclusion constraints wait on each other's uncommitted rows, and with several contenders PostgreSQL ends up in a chain
/// of deadlocks where nobody wins for a long time. Taking a transaction-scoped lock per desk and per user first makes
/// contenders queue instead: the second one sees the first one's committed booking and gets the ordinary conflict.
/// </summary>
/// <remarks>
/// The exclusion constraints stay the guarantee – the lock only avoids the deadlocks. Implemented per provider in
/// Infrastructure (PostgreSQL: <c>pg_advisory_xact_lock</c>; SQL Server would use <c>sp_getapplock</c>, ADR-019).
/// </remarks>
public interface IBookingWriteLock
{
    /// <summary>
    /// Starts a transaction on the application's <see cref="IAppDbContext"/> and takes a lock for every key (in a fixed
    /// order, so two callers never wait on each other crosswise). The locks are released when the transaction ends.
    /// </summary>
    /// <param name="keys">Ids to lock, e.g. the desk and the booking's user.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IBookingWriteScope> AcquireAsync(IReadOnlyCollection<Guid> keys, CancellationToken cancellationToken = default);
}

/// <summary>A transaction holding booking write locks. Disposing without <see cref="CommitAsync"/> rolls it back.</summary>
public interface IBookingWriteScope : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken = default);
}
