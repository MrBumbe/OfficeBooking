namespace OfficeBooking.Domain.Common;

/// <summary>Auditable entity that is deactivated instead of deleted once it is referenced (ADR-011).</summary>
public abstract class SoftDeletableEntity : AuditableEntity, ISoftDeletable
{
    public bool IsActive { get; private set; } = true;

    public DateTimeOffset? DeactivatedAt { get; private set; }

    /// <summary>Deactivates the entity. Idempotent: deactivating an inactive entity keeps the original timestamp.</summary>
    public void Deactivate(DateTimeOffset now)
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        DeactivatedAt = now.ToUniversalTime();
    }

    /// <summary>Reactivates the entity. Idempotent.</summary>
    public void Reactivate()
    {
        IsActive = true;
        DeactivatedAt = null;
    }
}
