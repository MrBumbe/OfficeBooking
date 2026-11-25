using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Policies;

/// <summary>Where the effective booking policy of a site comes from.</summary>
public enum PolicySource
{
    /// <summary>The site has its own (full) policy override.</summary>
    SiteOverride,

    /// <summary>The site uses the saved global default policy.</summary>
    GlobalDefault,

    /// <summary>
    /// No global default row exists yet (fresh non-dev installation): the built-in
    /// <see cref="BookingPolicySettings.Default"/> values apply until an admin saves the global policy.
    /// </summary>
    BuiltInDefault,
}

/// <summary>
/// The policy that governs bookings on a site and where it comes from. For <see cref="PolicySource.BuiltInDefault"/>
/// the policy is a transient, unsaved instance.
/// </summary>
public sealed record EffectivePolicy(BookingPolicy Policy, PolicySource Source)
{
    /// <summary>Effective policy = site override ?? saved global default ?? built-in default (ADR-018, ADR-031).</summary>
    public static EffectivePolicy Choose(BookingPolicy? siteOverride, BookingPolicy? globalDefault)
    {
        if (siteOverride is not null)
        {
            return new(siteOverride, PolicySource.SiteOverride);
        }

        return globalDefault is not null
            ? new(globalDefault, PolicySource.GlobalDefault)
            : new(BookingPolicy.CreateGlobalDefault(), PolicySource.BuiltInDefault);
    }
}

/// <summary>Resolves the booking policy that applies to a site. Used by booking validation (T14) and the admin preview.</summary>
public interface IBookingPolicyResolver
{
    /// <summary>Effective policy of <paramref name="siteId"/> (read without tracking – do not modify it).</summary>
    Task<EffectivePolicy> GetEffectivePolicyAsync(Guid siteId, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IBookingPolicyResolver"/>
public sealed class BookingPolicyResolver(IAppDbContext db) : IBookingPolicyResolver
{
    public async Task<EffectivePolicy> GetEffectivePolicyAsync(Guid siteId, CancellationToken cancellationToken = default)
    {
        // One query for both candidate rows (the site's override and the global default).
        var rows = await db.BookingPolicies.AsNoTracking()
            .Where(p => p.SiteId == siteId || p.SiteId == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return EffectivePolicy.Choose(
            rows.FirstOrDefault(p => p.SiteId == siteId),
            rows.FirstOrDefault(p => p.SiteId == null));
    }
}
