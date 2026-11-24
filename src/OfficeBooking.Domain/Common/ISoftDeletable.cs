namespace OfficeBooking.Domain.Common;

/// <summary>Entity that is deactivated rather than hard-deleted (ADR-011).</summary>
public interface ISoftDeletable
{
    bool IsActive { get; }

    DateTimeOffset? DeactivatedAt { get; }

    void Deactivate(DateTimeOffset now);

    void Reactivate();
}
