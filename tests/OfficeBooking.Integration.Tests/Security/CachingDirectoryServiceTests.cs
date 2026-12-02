using Microsoft.Extensions.Caching.Memory;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Infrastructure.Security.Directory;

namespace OfficeBooking.Integration.Tests.Security;

/// <summary>Group member cache in front of the directory (T25). No database needed.</summary>
public class CachingDirectoryServiceTests
{
    [Fact]
    public async Task GroupMembers_AreCached_PerNormalizedGroupName()
    {
        var inner = new CountingDirectory(["S-1-5-21-1-2-3-100"]);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var directory = new CachingDirectoryService(inner, cache, TimeSpan.FromMinutes(5));

        var first = await directory.GetGroupMemberSidsAsync("OB-Staff");
        var second = await directory.GetGroupMemberSidsAsync("DOMAIN\\ob-staff");

        Assert.Equal(["S-1-5-21-1-2-3-100"], first);
        Assert.Same(first, second);
        Assert.Equal(1, inner.MemberLookups);
    }

    [Fact]
    public async Task UnavailableDirectory_IsNotCached()
    {
        var inner = new CountingDirectory(null);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var directory = new CachingDirectoryService(inner, cache, TimeSpan.FromMinutes(5));

        Assert.Null(await directory.GetGroupMemberSidsAsync("OB-Staff"));
        inner.Members = ["S-1-5-21-1-2-3-100"];
        Assert.Equal(["S-1-5-21-1-2-3-100"], await directory.GetGroupMemberSidsAsync("OB-Staff"));
        Assert.Equal(2, inner.MemberLookups);
    }

    [Fact]
    public async Task ZeroDuration_AsksTheDirectoryEveryTime()
    {
        var inner = new CountingDirectory([]);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var directory = new CachingDirectoryService(inner, cache, TimeSpan.Zero);

        await directory.GetGroupMemberSidsAsync("OB-Staff");
        await directory.GetGroupMemberSidsAsync("OB-Staff");

        Assert.Equal(2, inner.MemberLookups);
    }

    [Fact]
    public async Task ConcurrentLookups_ShareOneDirectoryCall()
    {
        var release = new TaskCompletionSource();
        var inner = new CountingDirectory(["S-1-5-21-1-2-3-100"]) { Gate = release.Task };
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var directory = new CachingDirectoryService(inner, cache, TimeSpan.FromMinutes(5));

        var lookups = Enumerable.Range(0, 5).Select(_ => directory.GetGroupMemberSidsAsync("OB-Staff")).ToList();
        release.SetResult();
        await Task.WhenAll(lookups);

        Assert.Equal(1, inner.MemberLookups);
    }

    private sealed class CountingDirectory(IReadOnlyList<string>? members) : IDirectoryService
    {
        private int _memberLookups;

        public IReadOnlyList<string>? Members { get; set; } = members;

        public Task Gate { get; init; } = Task.CompletedTask;

        public int MemberLookups => Volatile.Read(ref _memberLookups);

        public Task<DirectoryUser?> FindBySidAsync(string objectSid, CancellationToken cancellationToken = default) =>
            Task.FromResult<DirectoryUser?>(null);

        public Task<IReadOnlyList<string>> GetGroupNamesAsync(string objectSid, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<bool?> GroupExistsAsync(string groupName, CancellationToken cancellationToken = default) =>
            Task.FromResult<bool?>(true);

        public async Task<IReadOnlyList<string>?> GetGroupMemberSidsAsync(string groupName, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _memberLookups);
            await Gate.ConfigureAwait(false);
            return Members;
        }
    }
}
