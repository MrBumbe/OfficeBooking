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

    /// <summary>
    /// How long the members of an AD group are cached per server (T25): people page, team pages, attendance and Group
    /// Manager roles. Zero = no cache. Membership changes in AD show up after at most this long.
    /// </summary>
    public TimeSpan GroupMemberCacheDuration { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// <see cref="DirectoryProviders.Fake"/> only: number of generated accounts <c>DOMAIN\perf.user0001</c>… added to the
    /// fictional directory, matching the scale data of <c>scripts/perf-db.ps1</c> (T25). 0 = none.
    /// </summary>
    public int FakeGeneratedUsers { get; set; }

    /// <summary>
    /// <see cref="DirectoryProviders.Fake"/> only: simulated duration of a group member lookup (an AD in-chain query over a
    /// large group takes seconds). Zero = immediate.
    /// </summary>
    public TimeSpan FakeGroupMemberLookupDelay { get; set; }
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
