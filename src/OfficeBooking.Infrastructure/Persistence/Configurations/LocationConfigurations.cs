using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Infrastructure.Persistence.Configurations;

internal sealed class SiteConfiguration : IEntityTypeConfiguration<Site>
{
    public void Configure(EntityTypeBuilder<Site> builder)
    {
        builder.HasSoftDeletableEntityBase();
        builder.Property(e => e.Name).HasMaxLength(Site.NameMaxLength).IsRequired();

        // Stored upper case by the domain (LocationCode), so a plain unique index is case-insensitive (ADR-019).
        builder.Property(e => e.Code).HasMaxLength(Site.CodeMaxLength).IsRequired();
        builder.Property(e => e.TimeZoneId).HasMaxLength(Site.TimeZoneIdMaxLength).IsRequired();
        builder.Property(e => e.Address).HasMaxLength(Site.AddressMaxLength);
        builder.Property(e => e.ExternalId).HasMaxLength(Site.ExternalIdMaxLength);

        builder.HasIndex(e => e.Code).IsUnique();

        // Case-sensitive in the database; the admin service additionally rejects case-insensitive duplicates (T10).
        builder.HasIndex(e => e.Name).IsUnique();
    }
}

internal sealed class BuildingConfiguration : IEntityTypeConfiguration<Building>
{
    public void Configure(EntityTypeBuilder<Building> builder)
    {
        builder.HasSoftDeletableEntityBase();
        builder.Property(e => e.Name).HasMaxLength(Building.NameMaxLength).IsRequired();

        // Unique per site (case-insensitive duplicates are rejected by the admin service, T10).
        builder.HasIndex(e => new { e.SiteId, e.Name }).IsUnique();

        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FloorConfiguration : IEntityTypeConfiguration<Floor>
{
    public void Configure(EntityTypeBuilder<Floor> builder)
    {
        builder.HasSoftDeletableEntityBase();
        builder.Property(e => e.Name).HasMaxLength(Floor.NameMaxLength).IsRequired();

        // Unique per building (case-insensitive duplicates are rejected by the admin service, T11).
        builder.HasIndex(e => new { e.BuildingId, e.Name }).IsUnique();

        builder.HasOne<Building>().WithMany().HasForeignKey(e => e.BuildingId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AreaConfiguration : IEntityTypeConfiguration<Area>
{
    public void Configure(EntityTypeBuilder<Area> builder)
    {
        builder.HasSoftDeletableEntityBase();
        builder.Property(e => e.Name).HasMaxLength(Area.NameMaxLength).IsRequired();

        // Unique per floor (case-insensitive duplicates are rejected by the admin service, T11).
        builder.HasIndex(e => new { e.FloorId, e.Name }).IsUnique();

        builder.HasOne<Floor>().WithMany().HasForeignKey(e => e.FloorId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DeskConfiguration : IEntityTypeConfiguration<Desk>
{
    public void Configure(EntityTypeBuilder<Desk> builder)
    {
        builder.HasSoftDeletableEntityBase();

        // Stored upper case by the domain (LocationCode) – unique per site.
        builder.Property(e => e.Code).HasMaxLength(Desk.CodeMaxLength).IsRequired();
        builder.Property(e => e.Name).HasMaxLength(Desk.NameMaxLength);
        builder.Property(e => e.ResourceType)
            .HasConversion<string>()
            .HasMaxLength(ConfigurationExtensions.EnumMaxLength)
            .IsRequired();
        builder.Property(e => e.QrToken).HasMaxLength(Desk.QrTokenMaxLength);
        builder.Property(e => e.ExternalId).HasMaxLength(Desk.ExternalIdMaxLength);

        builder.HasIndex(e => new { e.SiteId, e.Code }).IsUnique();
        builder.HasIndex(e => e.QrToken).IsUnique();

        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Area>().WithMany().HasForeignKey(e => e.AreaId).OnDelete(DeleteBehavior.Restrict);
    }
}
