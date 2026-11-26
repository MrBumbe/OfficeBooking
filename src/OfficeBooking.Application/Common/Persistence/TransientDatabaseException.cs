namespace OfficeBooking.Application.Common.Persistence;

/// <summary>
/// The database aborted the transaction because of a concurrent one (deadlock, serialization failure). Nothing was
/// saved; the same SaveChanges may be retried. Translated from the provider's error by the persistence layer (ADR-019).
/// </summary>
/// <remarks>
/// PostgreSQL reports a deadlock when two transactions insert conflicting rows for an exclusion constraint at the same
/// moment (each waits for the other's uncommitted row). A retry then sees the committed winner and fails with the
/// ordinary overlap error.
/// </remarks>
public sealed class TransientDatabaseException : Exception
{
    public TransientDatabaseException(string? reason, Exception? innerException)
        : base($"The database aborted the change because of a concurrent transaction ({reason ?? "unknown reason"}).", innerException)
    {
        Reason = reason;
    }

    /// <summary>Provider reason, e.g. <c>deadlock</c>.</summary>
    public string? Reason { get; }
}
