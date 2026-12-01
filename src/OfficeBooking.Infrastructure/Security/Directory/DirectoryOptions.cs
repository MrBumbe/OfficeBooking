using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Infrastructure.Security.Directory;

/// <summary>Directory settings (section <c>Directory</c>).</summary>
public sealed class DirectoryOptions
{
    public const string SectionName = "Directory";

    /// <summary><see cref="DirectoryProviders.ActiveDirectory"/> (default) or <see cref="DirectoryProviders.Fake"/> (Development/Testing only).</summary>
    public string Provider { get; set; } = DirectoryProviders.ActiveDirectory;

    /// <summary>DNS name of the AD domain to query. Empty = the domain the server is joined to.</summary>
    public string? Domain { get; set; }
}

/// <summary>Known values for <see cref="DirectoryOptions.Provider"/>.</summary>
public static class DirectoryProviders
{
    public const string ActiveDirectory = "ActiveDirectory";

    /// <summary>Fictional in-memory accounts (seeded test users).</summary>
    public const string Fake = "Fake";
}

/// <summary>Used where Active Directory cannot exist (non-Windows hosts): every lookup returns nothing.</summary>
internal sealed class UnavailableDirectoryService : IDirectoryService
{
    public Task<DirectoryUser?> FindBySidAsync(string objectSid, CancellationToken cancellationToken = default) =>
        Task.FromResult<DirectoryUser?>(null);

    public Task<IReadOnlyList<string>> GetGroupNamesAsync(string objectSid, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<bool?> GroupExistsAsync(string groupName, CancellationToken cancellationToken = default) =>
        Task.FromResult<bool?>(null);

    public Task<IReadOnlyList<string>?> GetGroupMemberSidsAsync(string groupName, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>?>(null);
}
