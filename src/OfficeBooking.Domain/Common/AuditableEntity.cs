namespace OfficeBooking.Domain.Common;

/// <summary>
/// Entity with creation/modification stamps. The stamps are set by the persistence layer
/// (EF Core SaveChanges interceptor) from <see cref="IClock"/> and the current user – never by domain code.
/// </summary>
/// <remarks>
/// Not to be confused with <see cref="IAudited"/>, which additionally writes full audit entries
/// (old/new values) for every change.
/// </remarks>
public abstract class AuditableEntity : Entity
{
    /// <summary>Max length of <see cref="CreatedBy"/>/<see cref="ModifiedBy"/> (a domain username).</summary>
    public const int ActorMaxLength = 256;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Domain username (<c>DOMAIN\name</c>) or a system identifier (e.g. <c>system</c>).</summary>
    public string? CreatedBy { get; private set; }

    public DateTimeOffset? ModifiedAt { get; private set; }

    public string? ModifiedBy { get; private set; }
}
