namespace OfficeBooking.Application.Common.Security;

/// <summary>
/// Port to the user directory (Active Directory in production, a fictional in-memory directory in dev/test).
/// Implementations must not throw for "user not found" or "directory unavailable" – they return <c>null</c> /
/// an empty list so sign-in still works with the data from the Windows principal.
/// </summary>
public interface IDirectoryService
{
    /// <summary>Looks up a user by AD object SID (<c>S-1-5-21-...</c>).</summary>
    /// <returns>The directory attributes, or <c>null</c> if the user is unknown or the directory is unavailable.</returns>
    Task<DirectoryUser?> FindBySidAsync(string objectSid, CancellationToken cancellationToken = default);

    /// <summary>Names (sAMAccountName) of the security groups the user belongs to, including nested groups.</summary>
    Task<IReadOnlyList<string>> GetGroupNamesAsync(string objectSid, CancellationToken cancellationToken = default);

    /// <summary>Whether a security group with this sAMAccountName (optionally <c>DOMAIN\group</c>) exists.</summary>
    /// <returns><c>true</c>/<c>false</c>, or <c>null</c> when the directory is unavailable (cannot verify).</returns>
    Task<bool?> GroupExistsAsync(string groupName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Object SIDs of the user accounts in a security group (sAMAccountName, optionally <c>DOMAIN\group</c>), including
    /// members of nested groups and users with the group as primary group (T17n: who can book on a site).
    /// </summary>
    /// <returns>The SIDs (upper case), or <c>null</c> when the group is unknown or the directory is unavailable.</returns>
    Task<IReadOnlyList<string>?> GetGroupMemberSidsAsync(string groupName, CancellationToken cancellationToken = default);
}

/// <summary>Directory attributes of a user. The sign-in name (<c>DOMAIN\name</c>) comes from the Windows principal.</summary>
/// <param name="ObjectSid">AD object SID in string form.</param>
/// <param name="DisplayName">AD <c>displayName</c>.</param>
/// <param name="Email">AD <c>mail</c>.</param>
/// <param name="Office">AD <c>physicalDeliveryOfficeName</c>.</param>
public sealed record DirectoryUser(string ObjectSid, string? DisplayName, string? Email, string? Office);
