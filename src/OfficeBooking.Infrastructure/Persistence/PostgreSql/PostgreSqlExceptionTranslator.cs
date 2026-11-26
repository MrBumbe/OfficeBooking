using Microsoft.EntityFrameworkCore;
using Npgsql;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Domain.Bookings;

namespace OfficeBooking.Infrastructure.Persistence.PostgreSql;

/// <summary>Translates PostgreSQL SQLSTATEs to provider-neutral exceptions (ADR-019).</summary>
internal sealed class PostgreSqlExceptionTranslator : IDbExceptionTranslator
{
    public Exception? Translate(DbUpdateException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception.InnerException is not PostgresException pg)
        {
            return null;
        }

        return pg.SqlState switch
        {
            PostgresErrorCodes.ExclusionViolation when pg.ConstraintName == PostgreSqlConstraintNames.BookingDeskOverlap =>
                new BookingConflictException(BookingConflictKind.Desk, exception),
            PostgresErrorCodes.ExclusionViolation when pg.ConstraintName == PostgreSqlConstraintNames.BookingUserOverlap =>
                new BookingConflictException(BookingConflictKind.User, exception),
            PostgresErrorCodes.UniqueViolation => new UniqueConstraintViolationException(pg.ConstraintName, exception),
            PostgresErrorCodes.ForeignKeyViolation => new ReferenceConstraintViolationException(pg.ConstraintName, exception),
            PostgresErrorCodes.DeadlockDetected => new TransientDatabaseException("deadlock", exception),
            PostgresErrorCodes.SerializationFailure => new TransientDatabaseException("serialization failure", exception),
            _ => null,
        };
    }
}
