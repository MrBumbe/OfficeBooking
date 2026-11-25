namespace OfficeBooking.Application.Common.Security;

/// <summary>
/// Who is performing the current change – used for <c>CreatedBy</c>/<c>ModifiedBy</c> stamps and audit entries.
/// The Infrastructure default reports <see cref="SystemName"/>; the web host registers the signed-in user.
/// </summary>
public interface ICurrentActor
{
    /// <summary>Name used for background jobs, seeding and other non-user changes.</summary>
    public const string SystemName = "system";

    /// <summary>Internal user id, or <c>null</c> for system actions.</summary>
    Guid? UserId { get; }

    /// <summary><c>DOMAIN\name</c> of the user, or <see cref="SystemName"/>.</summary>
    string Name { get; }
}
