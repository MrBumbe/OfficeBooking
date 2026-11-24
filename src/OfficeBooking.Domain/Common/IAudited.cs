namespace OfficeBooking.Domain.Common;

/// <summary>
/// Marker: every change to an entity implementing this interface is written to <c>audit_entries</c>
/// (old/new values) by the audit SaveChanges interceptor (ADR-010). Such entities must only be changed
/// through tracked EF Core changes – never <c>ExecuteUpdate</c>/<c>ExecuteDelete</c>.
/// </summary>
public interface IAudited;
