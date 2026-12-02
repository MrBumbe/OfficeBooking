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

        // T17g: existing sites get the default (translucent) through the migration's column default.
        builder.Property(e => e.PlanDeskFill)
            .HasConversion<string>()
            .HasMaxLength(ConfigurationExtensions.EnumMaxLength)
            .IsRequired();

        builder.HasIndex(e => e.Code).IsUnique();

        // T33: a calendar linked to a site cannot be deleted (the service checks first, the FK guarantees it).
        builder.HasOne<OfficeBooking.Domain.Holidays.HolidayCalendar>().WithMany()
            .HasForeignKey(e => e.HolidayCalendarId).OnDelete(DeleteBehavior.Restrict);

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
        builder.Property(e => e.Note).HasMaxLength(Desk.NoteMaxLength);

        builder.HasIndex(e => new { e.SiteId, e.Code }).IsUnique();
        builder.HasIndex(e => e.QrToken).IsUnique();

        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Area>().WithMany().HasForeignKey(e => e.AreaId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FloorPlanConfiguration : IEntityTypeConfiguration<FloorPlan>
{
    public void Configure(EntityTypeBuilder<FloorPlan> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();
        builder.Property(e => e.ImageContentType).HasMaxLength(FloorPlan.ContentTypeMaxLength).IsRequired();
        builder.Property(e => e.ImageSha256).HasMaxLength(FloorPlan.Sha256Length).IsRequired();
        builder.Property(e => e.FileName).HasMaxLength(FloorPlan.FileNameMaxLength);

        // One plan per floor for now (ADR-038) – relax this index to allow several plans per floor.
        builder.HasIndex(e => e.FloorId).IsUnique();

        builder.HasOne<Floor>().WithMany().HasForeignKey(e => e.FloorId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Image bytes in their own table so plan metadata queries never load them (binary column type is provider-neutral).</summary>
internal sealed class FloorPlanImageConfiguration : IEntityTypeConfiguration<FloorPlanImage>
{
    public void Configure(EntityTypeBuilder<FloorPlanImage> builder)
    {
        builder.HasKey(e => e.FloorPlanId);
        builder.Property(e => e.FloorPlanId).ValueGeneratedNever();
        builder.Property(e => e.Data).IsRequired();

        // Not audited, so the database may delete it together with its plan.
        builder.HasOne<FloorPlan>().WithOne().HasForeignKey<FloorPlanImage>(e => e.FloorPlanId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FloorPlanDeskConfiguration : IEntityTypeConfiguration<FloorPlanDesk>
{
    public void Configure(EntityTypeBuilder<FloorPlanDesk> builder)
    {
        builder.HasEntityKey();

        // A desk sits in one place – even when a floor gets several plans.
        builder.HasIndex(e => e.DeskId).IsUnique();
        builder.HasIndex(e => e.FloorPlanId);

        // Restrict: placements are audited, so the services remove them as tracked changes (no database cascade).
        builder.HasOne<FloorPlan>().WithMany().HasForeignKey(e => e.FloorPlanId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Desk>().WithMany().HasForeignKey(e => e.DeskId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FloorPlanAreaConfiguration : IEntityTypeConfiguration<FloorPlanArea>
{
    public void Configure(EntityTypeBuilder<FloorPlanArea> builder)
    {
        builder.HasEntityKey();
        builder.HasIndex(e => new { e.FloorPlanId, e.AreaId }).IsUnique();
        builder.HasIndex(e => e.AreaId);

        builder.HasOne<FloorPlan>().WithMany().HasForeignKey(e => e.FloorPlanId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Area>().WithMany().HasForeignKey(e => e.AreaId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EquipmentTagConfiguration : IEntityTypeConfiguration<EquipmentTag>
{
    public void Configure(EntityTypeBuilder<EquipmentTag> builder)
    {
        builder.HasSoftDeletableEntityBase();
        builder.Property(e => e.Name).HasMaxLength(EquipmentTag.NameMaxLength).IsRequired();

        // Unique per site (case-insensitive duplicates are rejected by the admin service, T17f).
        builder.HasIndex(e => new { e.SiteId, e.Name }).IsUnique();

        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DeskEquipmentConfiguration : IEntityTypeConfiguration<DeskEquipment>
{
    public void Configure(EntityTypeBuilder<DeskEquipment> builder)
    {
        builder.ToTable("desk_equipment");
        builder.HasEntityKey();
        builder.HasIndex(e => new { e.DeskId, e.EquipmentTagId }).IsUnique();
        builder.HasIndex(e => e.EquipmentTagId);

        // Restrict: assignments are audited, so the services remove them as tracked changes (no database cascade).
        builder.HasOne<Desk>().WithMany().HasForeignKey(e => e.DeskId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EquipmentTag>().WithMany().HasForeignKey(e => e.EquipmentTagId).OnDelete(DeleteBehavior.Restrict);
    }
}
