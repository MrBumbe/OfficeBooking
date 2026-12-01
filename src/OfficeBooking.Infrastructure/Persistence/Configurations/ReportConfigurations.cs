using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Reports;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Infrastructure.Persistence.Configurations;

internal sealed class ReportSubscriptionConfiguration : IEntityTypeConfiguration<ReportSubscription>
{
    public void Configure(EntityTypeBuilder<ReportSubscription> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();

        // One opt-in per user and site (T30); the job reads by site.
        builder.HasIndex(e => new { e.UserId, e.SiteId }).IsUnique();
        builder.HasIndex(e => e.SiteId);

        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReportMailDeliveryConfiguration : IEntityTypeConfiguration<ReportMailDelivery>
{
    public void Configure(EntityTypeBuilder<ReportMailDelivery> builder)
    {
        builder.HasEntityKey();

        builder.Property(e => e.Status)
            .HasConversion<string>()
            .HasMaxLength(ConfigurationExtensions.EnumMaxLength)
            .IsRequired();
        builder.Property(e => e.LastError).HasMaxLength(ReportMailDelivery.LastErrorMaxLength);

        // A link is sent at most once per recipient, site and month – also the job's idempotency key.
        builder.HasIndex(e => new { e.UserId, e.SiteId, e.Month }).IsUnique();
        builder.HasIndex(e => new { e.SiteId, e.Month });

        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}
