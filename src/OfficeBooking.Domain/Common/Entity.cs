namespace OfficeBooking.Domain.Common;

/// <summary>Base type for entities identified by a <see cref="Guid"/>.</summary>
/// <remarks>Ids are version 7 GUIDs (time ordered) for better index locality in PostgreSQL.</remarks>
public abstract class Entity
{
    public Guid Id { get; protected init; } = Guid.CreateVersion7();
}
