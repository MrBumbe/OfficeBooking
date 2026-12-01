using System.Collections.Concurrent;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Integration.Tests.Fixtures;

/// <summary>Directory with per-test group memberships (no users – provisioning falls back to the principal name).</summary>
internal sealed class StubDirectoryService : IDirectoryService
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _groups = new(StringComparer.OrdinalIgnoreCase);

    public int GroupLookups { get; private set; }

    public void SetGroups(string objectSid, params string[] groups) => _groups[objectSid] = groups;

    public Task<DirectoryUser?> FindBySidAsync(string objectSid, CancellationToken cancellationToken = default) =>
        Task.FromResult<DirectoryUser?>(null);

    public Task<IReadOnlyList<string>> GetGroupNamesAsync(string objectSid, CancellationToken cancellationToken = default)
    {
        GroupLookups++;
        return Task.FromResult(_groups.TryGetValue(objectSid, out var groups) ? groups : (IReadOnlyList<string>)[]);
    }

    /// <summary>What <see cref="GroupExistsAsync"/> answers (<c>null</c> = directory unavailable).</summary>
    public bool? GroupExists { get; set; }

    public Task<bool?> GroupExistsAsync(string groupName, CancellationToken cancellationToken = default) =>
        Task.FromResult(GroupExists);

    /// <summary>When <c>true</c>, member lookups answer <c>null</c> (directory unavailable).</summary>
    public bool MembersUnavailable { get; set; }

    /// <summary>Members of a group: every SID given to <see cref="SetGroups"/> with that group.</summary>
    public Task<IReadOnlyList<string>?> GetGroupMemberSidsAsync(string groupName, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>?>(MembersUnavailable
            ? null
            : [.. _groups.Where(g => g.Value.Contains(groupName, StringComparer.OrdinalIgnoreCase)).Select(g => g.Key.ToUpperInvariant())]);
}
