using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Users;

/// <summary>
/// A domain user, provisioned automatically from the Windows principal / Active Directory on first request.
/// Keyed by AD object SID (ADR-008); <see cref="DomainUsername"/> may change on rename.
/// </summary>
/// <remarks>
/// Only deactivation/reactivation is audited (<see cref="IPartiallyAudited"/>): provisioning, directory refreshes and
/// <see cref="LastSeenAt"/> updates would flood the audit log. Role changes are audited via <see cref="UserRoleAssignment"/>.
/// </remarks>
public sealed class User : SoftDeletableEntity, IPartiallyAudited
{
    public const int ObjectSidMaxLength = 184;
    public const int DomainUsernameMaxLength = 256;
    public const int DisplayNameMaxLength = 256;
    public const int EmailMaxLength = 320;
    public const int AdOfficeMaxLength = 128;
    public const int ExternalIdMaxLength = 100;

    private User()
    {
        ObjectSid = null!;
        DomainUsername = null!;
        NormalizedDomainUsername = null!;
        DisplayName = null!;
    }

    /// <summary>AD object SID in string form (<c>S-1-5-21-...</c>). Unique and immutable.</summary>
    public string ObjectSid { get; private set; }

    /// <summary><c>DOMAIN\name</c>.</summary>
    public string DomainUsername { get; private set; }

    /// <summary>
    /// Upper-case invariant form of <see cref="DomainUsername"/>, used for case-insensitive lookups so behaviour
    /// does not depend on the database collation (ADR-019).
    /// </summary>
    public string NormalizedDomainUsername { get; private set; }

    public string DisplayName { get; private set; }

    public string? Email { get; private set; }

    /// <summary>AD <c>physicalDeliveryOfficeName</c>, used to suggest a home site.</summary>
    public string? AdOffice { get; private set; }

    public Guid? HomeSiteId { get; private set; }

    public DateTimeOffset LastSeenAt { get; private set; }

    /// <summary>Last time the directory attributes were refreshed from AD.</summary>
    public DateTimeOffset DirectorySyncedAt { get; private set; }

    public string? ExternalId { get; private set; }

    public static User Create(
        string objectSid,
        string domainUsername,
        string? displayName,
        string? email,
        string? adOffice,
        DateTimeOffset now)
    {
        var sid = Guard.Required(objectSid, nameof(ObjectSid), ObjectSidMaxLength);
        if (!sid.StartsWith("S-", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainValidationException("ObjectSid.Invalid", "ObjectSid must be a SID in string form (S-1-...).");
        }

        var user = new User { ObjectSid = sid.ToUpperInvariant() };
        user.UpdateFromDirectory(domainUsername, displayName, email, adOffice, now);
        user.LastSeenAt = user.DirectorySyncedAt;
        return user;
    }

    /// <summary>Refreshes attributes read from Active Directory. Display name falls back to the username.</summary>
    public void UpdateFromDirectory(string domainUsername, string? displayName, string? email, string? adOffice, DateTimeOffset now)
    {
        DomainUsername = Guard.Required(domainUsername, nameof(DomainUsername), DomainUsernameMaxLength);
        NormalizedDomainUsername = NormalizeUsername(DomainUsername);
        DisplayName = Guard.Optional(displayName, nameof(DisplayName), DisplayNameMaxLength) ?? DomainUsername;
        Email = Guard.Optional(email, nameof(Email), EmailMaxLength);
        AdOffice = Guard.Optional(adOffice, nameof(AdOffice), AdOfficeMaxLength);
        DirectorySyncedAt = now.ToUniversalTime();
    }

    /// <summary>Normalizes a <c>DOMAIN\name</c> for comparison with <see cref="NormalizedDomainUsername"/>.</summary>
    public static string NormalizeUsername(string domainUsername)
    {
        ArgumentNullException.ThrowIfNull(domainUsername);
        return domainUsername.Trim().ToUpperInvariant();
    }

    public bool IsAuditedProperty(string propertyName) =>
        propertyName is nameof(IsActive) or nameof(DeactivatedAt);

    public void RecordSeen(DateTimeOffset now) => LastSeenAt = now.ToUniversalTime();

    public void SetHomeSite(Guid? siteId)
    {
        if (siteId == Guid.Empty)
        {
            throw new DomainValidationException("HomeSiteId.Invalid", "HomeSiteId must be a site id or null.");
        }

        HomeSiteId = siteId;
    }
}
