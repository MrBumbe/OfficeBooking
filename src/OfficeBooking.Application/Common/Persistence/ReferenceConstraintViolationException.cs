namespace OfficeBooking.Application.Common.Persistence;

/// <summary>
/// A delete (or insert/update) violated a foreign key, e.g. deleting a desk that a booking was added to meanwhile.
/// Translated from the provider's error by the persistence layer (ADR-019).
/// </summary>
public sealed class ReferenceConstraintViolationException : Exception
{
    public ReferenceConstraintViolationException(string? constraintName, Exception? innerException)
        : base($"The record is still referenced by other data ({constraintName ?? "unknown constraint"}).", innerException)
    {
        ConstraintName = constraintName;
    }

    /// <summary>Name of the violated foreign key, if the provider reports it.</summary>
    public string? ConstraintName { get; }
}
