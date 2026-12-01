using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Infrastructure.Persistence.Configurations;

internal sealed class BookingConfiguration : IEntityTypeConfiguration<Booking>
{
    public void Configure(EntityTypeBuilder<Booking> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();

        builder.Property(e => e.StartUtc).IsRequired();
        builder.Property(e => e.EndUtc).IsRequired();

        // Text, because the overlap exclusion constraints filter on status = 'Active' (ADR-018).
        builder.Property(e => e.Status)
            .HasConversion<string>()
            .HasMaxLength(ConfigurationExtensions.EnumMaxLength)
            .IsRequired();
        builder.Property(e => e.ExternalCalendarEventId).HasMaxLength(Booking.ExternalCalendarEventIdMaxLength);
        builder.Property(e => e.GuestName).HasMaxLength(Booking.GuestNameMaxLength);
        builder.Property(e => e.GuestCompany).HasMaxLength(Booking.GuestCompanyMaxLength);

        // Overlap guarantees are provider-specific (PostgreSQL: exclusion constraints in the migration, ADR-019).
        builder.HasIndex(e => new { e.DeskId, e.StartUtc });
        builder.HasIndex(e => new { e.UserId, e.StartUtc });
        builder.HasIndex(e => e.CancelledByUserId);

        builder.HasOne<Desk>().WithMany().HasForeignKey(e => e.DeskId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.CancelledByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BookingPolicyConfiguration : IEntityTypeConfiguration<BookingPolicy>
{
    public void Configure(EntityTypeBuilder<BookingPolicy> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();

        // [Flags] enum → integer.
        builder.Property(e => e.AllowedModes).IsRequired();
        builder.Property(e => e.WorkdayStart).IsRequired();
        builder.Property(e => e.WorkdayEnd).IsRequired();
        builder.Property(e => e.HalfDaySplit).IsRequired();

        // At most one global default (SiteId NULL) and one override per site – NULLs must compare equal
        // (PostgreSQL: NULLS NOT DISTINCT, applied in Persistence/PostgreSql).
        builder.HasIndex(e => e.SiteId).IsUnique();

        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}
