using Microsoft.EntityFrameworkCore;

namespace OfficeBooking.Infrastructure.Persistence;

/// <summary>
/// Maps provider-specific database errors to provider-neutral exceptions (ADR-019), e.g.
/// <c>BookingConflictException</c> or <c>UniqueConstraintViolationException</c>. One implementation per provider.
/// </summary>
public interface IDbExceptionTranslator
{
    /// <summary>Returns the translated exception (with <paramref name="exception"/> as inner exception), or <c>null</c> to rethrow as is.</summary>
    Exception? Translate(DbUpdateException exception);
}
