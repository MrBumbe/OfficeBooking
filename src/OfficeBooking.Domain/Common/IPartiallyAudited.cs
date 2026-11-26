namespace OfficeBooking.Domain.Common;

/// <summary>
/// An <see cref="IAudited"/> entity whose routine changes are not worth an audit entry (e.g. a user's last-seen time and
/// directory refreshes). Only modifications of the properties for which <see cref="IsAuditedProperty"/> returns
/// <c>true</c> are written – with just those properties; creating the entity is not audited.
/// </summary>
public interface IPartiallyAudited : IAudited
{
    bool IsAuditedProperty(string propertyName);
}
