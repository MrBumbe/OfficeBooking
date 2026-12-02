using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Integration;
using OfficeBooking.Domain.Logging;
using OfficeBooking.Domain.Settings;

namespace OfficeBooking.Infrastructure.Persistence.Configurations;

/// <summary>Append-only; no FKs so audit history survives and retention can delete freely.</summary>
internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedOnAdd();

        builder.Property(e => e.Timestamp).IsRequired();
        builder.Property(e => e.Username).HasMaxLength(AuditEntry.UsernameMaxLength).IsRequired();
        builder.Property(e => e.EntityType).HasMaxLength(AuditEntry.EntityTypeMaxLength).IsRequired();
        builder.Property(e => e.EntityId).HasMaxLength(AuditEntry.EntityIdMaxLength).IsRequired();
        builder.Property(e => e.Action).HasMaxLength(AuditEntry.ActionMaxLength).IsRequired();
        builder.Property(e => e.CorrelationId).HasMaxLength(AuditEntry.CorrelationIdMaxLength);

        // OldValues/NewValues: JSON column type is provider-specific (PostgreSQL: jsonb).
        builder.HasIndex(e => e.Timestamp);
        builder.HasIndex(e => new { e.EntityType, e.EntityId });
        builder.HasIndex(e => e.UserId);
        builder.HasIndex(e => e.SiteId);
    }
}

/// <summary>Append-only; written by the log sink (T08), shown in the System Logs portal (T18).</summary>
internal sealed class SystemLogConfiguration : IEntityTypeConfiguration<SystemLog>
{
    public void Configure(EntityTypeBuilder<SystemLog> builder)
    {
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedOnAdd();

        builder.Property(e => e.Timestamp).IsRequired();
        builder.Property(e => e.Level).HasMaxLength(SystemLog.LevelMaxLength).IsRequired();
        builder.Property(e => e.Message).IsRequired();
        builder.Property(e => e.Module).HasMaxLength(SystemLog.ModuleMaxLength);
        builder.Property(e => e.Action).HasMaxLength(SystemLog.ActionMaxLength);
        builder.Property(e => e.Username).HasMaxLength(SystemLog.UsernameMaxLength);
        builder.Property(e => e.CorrelationId).HasMaxLength(SystemLog.CorrelationIdMaxLength);
        builder.Property(e => e.RequestPath).HasMaxLength(SystemLog.RequestPathMaxLength);

        builder.HasIndex(e => e.Timestamp);
        builder.HasIndex(e => new { e.Level, e.Timestamp });
        builder.HasIndex(e => e.CorrelationId);
        builder.HasIndex(e => e.SiteId);
    }
}

internal sealed class AppSettingConfiguration : IEntityTypeConfiguration<AppSetting>
{
    public void Configure(EntityTypeBuilder<AppSetting> builder)
    {
        builder.HasKey(e => e.Key);
        builder.Property(e => e.Key).HasMaxLength(AppSetting.KeyMaxLength);
        builder.Property(e => e.NormalizedKey).HasMaxLength(AppSetting.KeyMaxLength).IsRequired();
        builder.Property(e => e.Value).HasMaxLength(AppSetting.ValueMaxLength).IsRequired();
        builder.Property(e => e.Description).HasMaxLength(AppSetting.DescriptionMaxLength);
        builder.Property(e => e.ModifiedAt).IsRequired();
        builder.Property(e => e.ModifiedBy).HasMaxLength(AuditableEntity.ActorMaxLength);

        builder.HasIndex(e => e.NormalizedKey).IsUnique();
    }
}

/// <summary>The custom logo (T31, ADR-061): a single row (id fixed by the domain), bytes in a provider-neutral binary column. Not audited.</summary>
internal sealed class BrandLogoConfiguration : IEntityTypeConfiguration<BrandLogo>
{
    public void Configure(EntityTypeBuilder<BrandLogo> builder)
    {
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.ContentType).HasMaxLength(BrandLogo.ContentTypeMaxLength).IsRequired();
        builder.Property(e => e.Sha256).HasMaxLength(BrandLogo.Sha256Length).IsRequired();
        builder.Property(e => e.Data).IsRequired();
        builder.Property(e => e.UploadedAt).IsRequired();
        builder.Property(e => e.UploadedBy).HasMaxLength(AuditableEntity.ActorMaxLength);
    }
}

internal sealed class IntegrationOutboxMessageConfiguration : IEntityTypeConfiguration<IntegrationOutboxMessage>
{
    public void Configure(EntityTypeBuilder<IntegrationOutboxMessage> builder)
    {
        builder.ToTable("integration_outbox_messages");
        builder.HasEntityKey();

        builder.Property(e => e.Type).HasMaxLength(IntegrationOutboxMessage.TypeMaxLength).IsRequired();
        builder.Property(e => e.Payload).IsRequired();
        builder.Property(e => e.OccurredAt).IsRequired();
        builder.Property(e => e.LastError).HasMaxLength(IntegrationOutboxMessage.LastErrorMaxLength);

        // Dispatcher picks unprocessed messages in order.
        builder.HasIndex(e => new { e.ProcessedAt, e.OccurredAt });
    }
}
