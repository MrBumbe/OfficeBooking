using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Infrastructure.Security.Directory;

/// <summary>In-memory directory with the fictional <see cref="FakeDirectoryAccounts"/> (Development/Testing only).</summary>
internal sealed class FakeDirectoryService : IDirectoryService
{
    private readonly Dictionary<string, FakeDirectoryAccount> _accounts;

    public FakeDirectoryService()
        : this(FakeDirectoryAccounts.All)
    {
    }

    public FakeDirectoryService(IEnumerable<FakeDirectoryAccount> accounts) =>
        _accounts = accounts.ToDictionary(a => a.ObjectSid, StringComparer.OrdinalIgnoreCase);

    public Task<DirectoryUser?> FindBySidAsync(string objectSid, CancellationToken cancellationToken = default) =>
        Task.FromResult(_accounts.TryGetValue(objectSid, out var a) ? new DirectoryUser(a.ObjectSid, a.DisplayName, a.Email, a.Office) : null);

    /// <summary>The account's groups plus <c>Domain Users</c> – every user is a member, as in Active Directory.</summary>
    public Task<IReadOnlyList<string>> GetGroupNamesAsync(string objectSid, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(
            [.. (_accounts.TryGetValue(objectSid, out var a) ? a.Groups : []), FakeDirectoryAccounts.DomainUsersGroup]);

    public Task<bool?> GroupExistsAsync(string groupName, CancellationToken cancellationToken = default)
    {
        var name = Domain.Users.RoleGroupMapping.NormalizeGroupName(groupName);
        var exists = FakeDirectoryAccounts.Groups.Concat(_accounts.Values.SelectMany(a => a.Groups))
            .Any(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult<bool?>(exists);
    }
}
