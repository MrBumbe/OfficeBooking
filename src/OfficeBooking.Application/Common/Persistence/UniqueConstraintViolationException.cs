namespace OfficeBooking.Application.Common.Persistence;

/// <summary>
/// A change violated a unique index (e.g. duplicate desk code on a site). Translated from the provider's
/// error by the persistence layer so application code never inspects provider error codes (ADR-019).
/// </summary>
public sealed class UniqueConstraintViolationException : Exception
{
    public UniqueConstraintViolationException(string? constraintName, Exception? innerException)
        : base($"A record with the same unique value already exists ({constraintName ?? "unknown constraint"}).", innerException)
    {
        ConstraintName = constraintName;
    }

    /// <summary>Name of the violated index/constraint (e.g. <c>ix_desks_site_id_code</c>), if the provider reports it.</summary>
    public string? ConstraintName { get; }
}
