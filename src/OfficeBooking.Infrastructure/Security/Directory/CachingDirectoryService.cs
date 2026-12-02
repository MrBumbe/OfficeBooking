using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Infrastructure.Security.Directory;

/// <summary>
/// Caches the members of AD groups for <see cref="DirectoryOptions.GroupMemberCacheDuration"/> per server (T25). The
/// people page, the team pages, attendance and every Group Manager's role resolution ask for the members of the same
/// groups – an in-chain query over a large group (<c>Domain Users</c>) takes seconds in Active Directory. Concurrent
/// lookups of the same group share one directory call. Unknown groups / an unavailable directory (<c>null</c>) and
/// failures are not cached, so the next request asks again. All other calls go straight to the directory.
/// </summary>
internal sealed class CachingDirectoryService(IDirectoryService inner, IMemoryCache cache, TimeSpan duration) : IDirectoryService
{
    private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<string>?>>> _pending = new(StringComparer.Ordinal);

    /// <summary>Cache key of a group (normalized name, without domain prefix).</summary>
    internal static string CacheKey(string groupName) =>
        "ob:group-members:" + Domain.Users.RoleGroupMapping.NormalizeGroupName(groupName);

    public Task<DirectoryUser?> FindBySidAsync(string objectSid, CancellationToken cancellationToken = default) =>
        inner.FindBySidAsync(objectSid, cancellationToken);

    public Task<IReadOnlyList<string>> GetGroupNamesAsync(string objectSid, CancellationToken cancellationToken = default) =>
        inner.GetGroupNamesAsync(objectSid, cancellationToken);

    public Task<bool?> GroupExistsAsync(string groupName, CancellationToken cancellationToken = default) =>
        inner.GroupExistsAsync(groupName, cancellationToken);

    public async Task<IReadOnlyList<string>?> GetGroupMemberSidsAsync(string groupName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groupName);
        if (duration <= TimeSpan.Zero)
        {
            return await inner.GetGroupMemberSidsAsync(groupName, cancellationToken).ConfigureAwait(false);
        }

        var key = CacheKey(groupName);
        if (cache.TryGetValue(key, out IReadOnlyList<string>? cached) && cached is not null)
        {
            return cached;
        }

        // One directory call per group at a time; it is not cancelled by the first caller's request.
        var lookup = _pending.GetOrAdd(key, _ => new Lazy<Task<IReadOnlyList<string>?>>(() => LoadAsync(key, groupName)));
        return await lookup.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<string>?> LoadAsync(string key, string groupName)
    {
        try
        {
            var sids = await inner.GetGroupMemberSidsAsync(groupName, CancellationToken.None).ConfigureAwait(false);
            if (sids is not null)
            {
                cache.Set(key, sids, duration);
            }

            return sids;
        }
        finally
        {
            _pending.TryRemove(key, out _);
        }
    }
}
