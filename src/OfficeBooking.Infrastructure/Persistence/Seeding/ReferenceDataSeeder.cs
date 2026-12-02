using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Infrastructure.Persistence.Seeding;

/// <summary>
/// Reference data every installation needs, in every environment (T24, ADR-059): the global default booking policy,
/// created with the built-in defaults when it is missing. Idempotent – never changes an existing row. Inserted through
/// the tracked <see cref="AppDbContext"/>, so the row is stamped and audited (actor <c>system</c>).
/// Default <c>app_settings</c> are not needed: missing keys fall back to defaults in code (ADR-051).
/// </summary>
internal static class ReferenceDataSeeder
{
    /// <returns><c>true</c> if the global default policy was created; <c>false</c> if it already existed.</returns>
    public static async Task<bool> EnsureAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (await db.BookingPolicies.AnyAsync(p => p.SiteId == null, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var policy = BookingPolicy.CreateGlobalDefault();
        db.BookingPolicies.Add(policy);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (UniqueConstraintViolationException)
        {
            // Another server (or a Global Admin) created it in the meantime – the unique index allows only one.
            db.Entry(policy).State = EntityState.Detached;
            return false;
        }
    }
}
