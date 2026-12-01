using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Users;

namespace OfficeBooking.Web.Security;

/// <summary>
/// Maps the authenticated Windows (or impersonated) principal to an application user: upserts the <c>users</c> row by
/// SID (ADR-008), resolves its administrative roles (<see cref="IUserAccessResolver"/>, ADR-024), caches both per server
/// for <see cref="UserIdentityOptions.UserCacheDuration"/> and adds <see cref="AppClaimTypes.UserId"/> /
/// <see cref="AppClaimTypes.DisplayName"/> plus <see cref="AppClaimTypes.Role"/> / <see cref="AppClaimTypes.AdminSite"/>.
/// Deactivated users get no claims at all, so the fallback authorization policy denies them (403).
/// </summary>
public sealed class UserProvisioningClaimsTransformation(
    IServiceScopeFactory scopeFactory,
    IHttpContextAccessor httpContextAccessor,
    IMemoryCache cache,
    UserAccessCache accessCache,
    IOptions<UserIdentityOptions> options,
    ILogger<UserProvisioningClaimsTransformation> logger) : IClaimsTransformation
{
    // Striped locks: bounded memory regardless of the number of users.
    private static readonly SemaphoreSlim[] Gates = [.. Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1))];

    /// <summary>
    /// Cache key of a provisioned user and its roles – remove it to force a reload on the next request (e.g. after role
    /// changes or deactivation). Without removal, changes take effect after <see cref="UserIdentityOptions.UserCacheDuration"/>.
    /// </summary>
    public static string CacheKey(string objectSid)
    {
        ArgumentNullException.ThrowIfNull(objectSid);
        return "ob:user:" + objectSid.ToUpperInvariant();
    }

    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Identity is not { IsAuthenticated: true } identity
            || principal.HasClaim(c => c.Type == AppClaimTypes.UserId))
        {
            return principal;
        }

        var sid = principal.FindFirstValue(ClaimTypes.PrimarySid);
        if (string.IsNullOrWhiteSpace(sid) || string.IsNullOrWhiteSpace(identity.Name))
        {
            logger.LogWarning("Authenticated principal {Username} ({AuthenticationType}) has no SID; user is not provisioned",
                identity.Name, identity.AuthenticationType);
            return principal;
        }

        var signedIn = new SignedInIdentity(sid, identity.Name);
        CachedUser cached;
        try
        {
            cached = await GetOrProvisionAsync(signedIn).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && AnonymousEndpoint.IsCurrent(httpContextAccessor.HttpContext))
        {
            // /health, error and status pages must keep working while the database is down.
            logger.LogWarning(ex, "User {Username} could not be provisioned on anonymous endpoint {Path}",
                signedIn.DomainUsername, httpContextAccessor.HttpContext?.Request.Path.Value);
            return principal;
        }

        var (user, access, _) = cached;
        if (!user.IsActive)
        {
            return principal;
        }

        var claims = new List<Claim>
        {
            new(AppClaimTypes.UserId, user.Id.ToString("D", CultureInfo.InvariantCulture)),
            new(AppClaimTypes.DisplayName, user.DisplayName),
        };
        if (access.IsGlobalAdmin)
        {
            claims.Add(new Claim(AppClaimTypes.Role, AppRoles.GlobalAdmin));
        }

        if (access.IsSiteAdmin)
        {
            claims.Add(new Claim(AppClaimTypes.Role, AppRoles.SiteAdmin));
            claims.AddRange(access.AdminSiteIds.Select(id => new Claim(AppClaimTypes.AdminSite, id.ToString("D", CultureInfo.InvariantCulture))));
        }

        if (access.IsSiteManager)
        {
            claims.Add(new Claim(AppClaimTypes.Role, AppRoles.SiteManager));
            claims.AddRange(access.ManagedSiteIds.Select(id => new Claim(AppClaimTypes.ManagedSite, id.ToString("D", CultureInfo.InvariantCulture))));
        }

        if (access.IsPowerUser)
        {
            claims.Add(new Claim(AppClaimTypes.Role, AppRoles.PowerUser));
            claims.AddRange(access.PowerUserSiteIds.Select(id => new Claim(AppClaimTypes.PowerUserSite, id.ToString("D", CultureInfo.InvariantCulture))));
        }

        if (access.IsGroupManager)
        {
            claims.Add(new Claim(AppClaimTypes.Role, AppRoles.GroupManager));
            foreach (var (siteId, members) in access.TeamMemberIds)
            {
                claims.Add(new Claim(AppClaimTypes.TeamSite, siteId.ToString("D", CultureInfo.InvariantCulture)));
                claims.AddRange(members.Select(id => new Claim(AppClaimTypes.TeamMember, ClaimsPrincipalExtensions.TeamMemberValue(siteId, id))));
            }
        }

        claims.AddRange(access.BookingSites.Select(g => new Claim(AppClaimTypes.BookingSite, ClaimsPrincipalExtensions.BookingSiteValue(g.Key, g.Value))));

        var result = principal.Clone();
        result.AddIdentity(new ClaimsIdentity(claims, AppClaimTypes.AuthenticationType));
        return result;
    }

    /// <summary>
    /// Cached user, or provisioning under a per-SID lock so concurrent first requests on this server do the work once.
    /// A cached entry from before an account rename, or from before <see cref="UserAccessCache.InvalidateAll"/>, is
    /// reloaded so the stored username follows the principal and group mapping changes apply.
    /// </summary>
    private async Task<CachedUser> GetOrProvisionAsync(SignedInIdentity identity)
    {
        var key = CacheKey(identity.ObjectSid);
        if (cache.TryGetValue(key, out CachedUser? cached) && cached is not null && IsCurrent(cached, identity))
        {
            return cached;
        }

        var gate = Gates[(int)((uint)StringComparer.Ordinal.GetHashCode(key) % (uint)Gates.Length)];
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (cache.TryGetValue(key, out cached) && cached is not null && IsCurrent(cached, identity))
            {
                return cached;
            }

            var generation = accessCache.Generation; // read before loading: an invalidation during the load wins
            var user = await ProvisionAsync(identity, generation).ConfigureAwait(false);
            cache.Set(key, user, options.Value.UserCacheDuration);
            return user;
        }
        finally
        {
            gate.Release();
        }

        bool IsCurrent(CachedUser cached, SignedInIdentity identity) =>
            cached.Generation == accessCache.Generation
            && string.Equals(cached.User.DomainUsername, identity.DomainUsername, StringComparison.Ordinal);
    }

    /// <summary>
    /// Runs provisioning in its own scope (own change tracker). Concurrent first requests of the same user race on the
    /// unique SID index (insert) or the row version (last-seen update); the losers retry and then find the fresh row.
    /// Roles are resolved in the same scope once the user row is settled.
    /// </summary>
    private async Task<CachedUser> ProvisionAsync(SignedInIdentity identity, long generation)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            var scope = scopeFactory.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var service = scope.ServiceProvider.GetRequiredService<IUserProvisioningService>();
                ProvisionedUser user;
                try
                {
                    user = await service.EnsureUserAsync(identity).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < maxAttempts && ex is UniqueConstraintViolationException or DbUpdateConcurrencyException)
                {
                    logger.LogInformation("User {Username} was updated concurrently by another request (attempt {Attempt}); retrying",
                        identity.DomainUsername, attempt);
                    continue;
                }

                var access = await scope.ServiceProvider.GetRequiredService<IUserAccessResolver>().ResolveAsync(user).ConfigureAwait(false);
                return new CachedUser(user, access, generation);
            }
        }
    }

    private sealed record CachedUser(ProvisionedUser User, UserAccess Access, long Generation);
}

/// <summary>
/// <see cref="IUserAccessCache"/> over the cache of <see cref="UserProvisioningClaimsTransformation"/>: one user is
/// removed by key; "all users" bumps a generation number that every cached entry is compared with.
/// </summary>
public sealed class UserAccessCache(IMemoryCache cache) : IUserAccessCache
{
    private long _generation;

    /// <summary>Changes whenever <see cref="InvalidateAll"/> is called.</summary>
    public long Generation => Interlocked.Read(ref _generation);

    public void InvalidateUser(string objectSid) => cache.Remove(UserProvisioningClaimsTransformation.CacheKey(objectSid));

    public void InvalidateAll() => Interlocked.Increment(ref _generation);
}
