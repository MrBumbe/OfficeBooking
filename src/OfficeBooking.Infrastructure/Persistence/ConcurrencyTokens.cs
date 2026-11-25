using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Logging;

namespace OfficeBooking.Infrastructure.Persistence;

/// <summary>
/// Which entities get an optimistic concurrency token. The token is a provider-specific shadow property
/// (ADR-019: <c>xmin</c> on PostgreSQL), so domain entities carry no version property. Append-only tables are excluded.
/// </summary>
internal static class ConcurrencyTokens
{
    /// <summary>Name of the shadow property holding the row version.</summary>
    public const string PropertyName = Application.Common.Persistence.RowVersions.PropertyName;

    public static bool AppliesTo(Type clrType) => clrType != typeof(AuditEntry) && clrType != typeof(SystemLog);
}
