namespace OfficeBooking.Application.Users;

/// <summary>Identity of the signed-in Windows principal (what authentication tells us, before the database).</summary>
/// <param name="ObjectSid">User SID (<c>S-1-5-21-...</c>) – the stable key (ADR-008).</param>
/// <param name="DomainUsername">Sign-in name <c>DOMAIN\name</c>; may change when the account is renamed.</param>
public sealed record SignedInIdentity(string ObjectSid, string DomainUsername);

/// <summary>The application user a principal maps to after provisioning.</summary>
public sealed record ProvisionedUser(Guid Id, string ObjectSid, string DomainUsername, string DisplayName, bool IsActive);

/// <summary>Creates or refreshes the <c>users</c> row for a signed-in principal.</summary>
public interface IUserProvisioningService
{
    /// <summary>
    /// Finds the user by SID or creates it from directory data (falling back to the principal's name when the
    /// directory has nothing). Refreshes directory attributes when older than
    /// <see cref="UserIdentityOptions.DirectoryRefreshInterval"/> and records the user as seen.
    /// </summary>
    /// <exception cref="Common.Persistence.UniqueConstraintViolationException">
    /// Another request created the same user concurrently – retry with a fresh context.
    /// </exception>
    Task<ProvisionedUser> EnsureUserAsync(SignedInIdentity identity, CancellationToken cancellationToken = default);
}

/// <summary>Settings for user identity handling (section <c>Identity</c>).</summary>
public sealed class UserIdentityOptions
{
    public const string SectionName = "Identity";

    /// <summary>How long a provisioned user is cached per server before the database is consulted again.</summary>
    public TimeSpan UserCacheDuration { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Minimum age of the directory attributes before they are re-read from AD.</summary>
    public TimeSpan DirectoryRefreshInterval { get; set; } = TimeSpan.FromHours(1);
}
