using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OfficeBooking.Domain.Holidays;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Infrastructure.Persistence.Configurations;

internal sealed class HolidayCalendarConfiguration : IEntityTypeConfiguration<HolidayCalendar>
{
    public void Configure(EntityTypeBuilder<HolidayCalendar> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();
        builder.Property(e => e.Name).HasMaxLength(HolidayCalendar.NameMaxLength).IsRequired();
        builder.Property(e => e.RuleSet).HasMaxLength(HolidayCalendar.RuleSetMaxLength);

        // Case-insensitive duplicates are rejected by the admin service (T33).
        builder.HasIndex(e => e.Name).IsUnique();
    }
}

internal sealed class HolidayConfiguration : IEntityTypeConfiguration<Holiday>
{
    public void Configure(EntityTypeBuilder<Holiday> builder)
    {
        builder.HasEntityKey();
        builder.Property(e => e.Name).HasMaxLength(Holiday.NameMaxLength).IsRequired();

        // One entry per calendar and day; also the lookup index of the booking pages (calendar + date range).
        builder.HasIndex(e => new { e.CalendarId, e.Date }).IsUnique();

        // Restrict: entries are audited, so the service removes them as tracked changes before the calendar.
        builder.HasOne<HolidayCalendar>().WithMany().HasForeignKey(e => e.CalendarId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SiteHolidayOptOutConfiguration : IEntityTypeConfiguration<SiteHolidayOptOut>
{
    public void Configure(EntityTypeBuilder<SiteHolidayOptOut> builder)
    {
        builder.HasEntityKey();
        builder.HasIndex(e => new { e.SiteId, e.Date }).IsUnique();
        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SiteClosureDayConfiguration : IEntityTypeConfiguration<SiteClosureDay>
{
    public void Configure(EntityTypeBuilder<SiteClosureDay> builder)
    {
        builder.HasEntityKey();
        builder.Property(e => e.Name).HasMaxLength(SiteClosureDay.NameMaxLength).IsRequired();
        builder.HasIndex(e => new { e.SiteId, e.Date }).IsUnique();
        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class HolidayReminderSubscriptionConfiguration : IEntityTypeConfiguration<HolidayReminderSubscription>
{
    public void Configure(EntityTypeBuilder<HolidayReminderSubscription> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();
        builder.HasIndex(e => e.UserId).IsUnique();
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class HolidayReminderDeliveryConfiguration : IEntityTypeConfiguration<HolidayReminderDelivery>
{
    public void Configure(EntityTypeBuilder<HolidayReminderDelivery> builder)
    {
        builder.HasEntityKey();
        builder.Property(e => e.Status)
            .HasConversion<string>()
            .HasMaxLength(ConfigurationExtensions.EnumMaxLength)
            .IsRequired();
        builder.Property(e => e.LastError).HasMaxLength(HolidayReminderDelivery.LastErrorMaxLength);

        // Sent at most once per recipient and year – the job's idempotency key.
        builder.HasIndex(e => new { e.UserId, e.Year }).IsUnique();
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
