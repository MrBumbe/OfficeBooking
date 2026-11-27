using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Application.Users;

/// <summary>
/// The signed-in user's own settings (T17k, ADR-046): the home site – the site booking and occupancy open on. With
/// access to exactly one site that site is the home site automatically; with several the user picks one of them.
/// </summary>
public interface IProfileService
{
    /// <summary>Sets (or clears with <c>null</c>) the current user's home site; it must be a site the user reaches.</summary>
    Task<AdminResult> SetHomeSiteAsync(Guid? siteId, CancellationToken cancellationToken = default);

    /// <summary>The current user's stored home site, if any (callers check it is still in their site list).</summary>
    Task<Guid?> GetHomeSiteIdAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IProfileService"/>
public sealed partial class ProfileService(
    IAppDbContext db,
    ICurrentActor actor,
    IAccessScope scope,
    IClock clock,
    ILogger<ProfileService> logger) : IProfileService
{
    public async Task<Guid?> GetHomeSiteIdAsync(CancellationToken cancellationToken = default) =>
        actor.UserId is not { } userId
            ? null
            : await db.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.HomeSiteId)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

    public async Task<AdminResult> SetHomeSiteAsync(Guid? siteId, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation("Profile", "SetHomeSite", siteId);
        if (actor.UserId is not { } userId)
        {
            return AdminResult.Forbidden();
        }

        if (siteId is { } id)
        {
            var site = await db.Sites.AsNoTracking()
                .Where(s => s.Id == id && s.IsActive)
                .Select(s => new { s.Id, s.TimeZoneId })
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (site is null || !SiteReach.CanReach(scope, site.Id, site.TimeZoneId, clock.UtcNow))
            {
                LogRejected(id);
                return AdminResult.Invalid("HomeSite", "Choose one of the sites you can book on.");
            }
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminResult.NotFound();
        }

        user.SetHomeSite(siteId);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        LogHomeSiteSet(siteId);
        return AdminResult.Ok();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Home site set to {HomeSiteId}")]
    private partial void LogHomeSiteSet(Guid? homeSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Home site {HomeSiteId} rejected: not a site the user reaches")]
    private partial void LogRejected(Guid homeSiteId);
}
