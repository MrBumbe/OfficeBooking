using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Persistence;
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

        var (user, access) = cached;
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

        var result = principal.Clone();
        result.AddIdentity(new ClaimsIdentity(claims, AppClaimTypes.AuthenticationType));
        return result;
    }

    /// <summary>
    /// Cached user, or provisioning under a per-SID lock so concurrent first requests on this server do the work once.
    /// A cached entry from before an account rename is reloaded so the stored username follows the principal.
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

            var user = await ProvisionAsync(identity).ConfigureAwait(false);
            cache.Set(key, user, options.Value.UserCacheDuration);
            return user;
        }
        finally
        {
            gate.Release();
        }

        static bool IsCurrent(CachedUser cached, SignedInIdentity identity) =>
            string.Equals(cached.User.DomainUsername, identity.DomainUsername, StringComparison.Ordinal);
    }

    /// <summary>
    /// Runs provisioning in its own scope (own change tracker). Concurrent first requests of the same user race on the
    /// unique SID index (insert) or the row version (last-seen update); the losers retry and then find the fresh row.
    /// Roles are resolved in the same scope once the user row is settled.
    /// </summary>
    private async Task<CachedUser> ProvisionAsync(SignedInIdentity identity)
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
                return new CachedUser(user, access);
            }
        }
    }

    private sealed record CachedUser(ProvisionedUser User, UserAccess Access);
}
