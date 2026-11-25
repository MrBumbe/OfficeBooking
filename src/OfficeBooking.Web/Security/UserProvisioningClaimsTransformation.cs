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
/// SID (ADR-008), caches the result per server for <see cref="UserIdentityOptions.UserCacheDuration"/> and adds
/// <see cref="AppClaimTypes.UserId"/> / <see cref="AppClaimTypes.DisplayName"/>. Deactivated users get no user id claim,
/// so the fallback authorization policy denies them (403).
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

    /// <summary>Cache key of a provisioned user – remove it to force a reload on the next request (e.g. after role changes).</summary>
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
        ProvisionedUser user;
        try
        {
            user = await GetOrProvisionAsync(signedIn).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && AnonymousEndpoint.IsCurrent(httpContextAccessor.HttpContext))
        {
            // /health, error and status pages must keep working while the database is down.
            logger.LogWarning(ex, "User {Username} could not be provisioned on anonymous endpoint {Path}",
                signedIn.DomainUsername, httpContextAccessor.HttpContext?.Request.Path.Value);
            return principal;
        }

        if (!user.IsActive)
        {
            return principal;
        }

        var result = principal.Clone();
        result.AddIdentity(new ClaimsIdentity(
            [
                new Claim(AppClaimTypes.UserId, user.Id.ToString("D", CultureInfo.InvariantCulture)),
                new Claim(AppClaimTypes.DisplayName, user.DisplayName),
            ],
            AppClaimTypes.AuthenticationType));
        return result;
    }

    /// <summary>
    /// Cached user, or provisioning under a per-SID lock so concurrent first requests on this server do the work once.
    /// A cached entry from before an account rename is reloaded so the stored username follows the principal.
    /// </summary>
    private async Task<ProvisionedUser> GetOrProvisionAsync(SignedInIdentity identity)
    {
        var key = CacheKey(identity.ObjectSid);
        if (cache.TryGetValue(key, out ProvisionedUser? cached) && cached is not null && IsCurrent(cached, identity))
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

        static bool IsCurrent(ProvisionedUser user, SignedInIdentity identity) =>
            string.Equals(user.DomainUsername, identity.DomainUsername, StringComparison.Ordinal);
    }

    /// <summary>
    /// Runs provisioning in its own scope (own change tracker). Concurrent first requests of the same user race on the
    /// unique SID index (insert) or the row version (last-seen update); the losers retry and then find the fresh row.
    /// </summary>
    private async Task<ProvisionedUser> ProvisionAsync(SignedInIdentity identity)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            var scope = scopeFactory.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var service = scope.ServiceProvider.GetRequiredService<IUserProvisioningService>();
                try
                {
                    return await service.EnsureUserAsync(identity).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < maxAttempts && ex is UniqueConstraintViolationException or DbUpdateConcurrencyException)
                {
                    logger.LogInformation("User {Username} was updated concurrently by another request (attempt {Attempt}); retrying",
                        identity.DomainUsername, attempt);
                }
            }
        }
    }
}
