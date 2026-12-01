using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.HasSoftDeletableEntityBase();

        builder.Property(e => e.ObjectSid).HasMaxLength(User.ObjectSidMaxLength).IsRequired();
        builder.Property(e => e.DomainUsername).HasMaxLength(User.DomainUsernameMaxLength).IsRequired();
        builder.Property(e => e.NormalizedDomainUsername).HasMaxLength(User.DomainUsernameMaxLength).IsRequired();
        builder.Property(e => e.DisplayName).HasMaxLength(User.DisplayNameMaxLength).IsRequired();
        builder.Property(e => e.Email).HasMaxLength(User.EmailMaxLength);
        builder.Property(e => e.AdOffice).HasMaxLength(User.AdOfficeMaxLength);
        builder.Property(e => e.ExternalId).HasMaxLength(User.ExternalIdMaxLength);

        // SID is the stable identity (ADR-008). Usernames can be renamed/reused, so that index is not unique.
        builder.HasIndex(e => e.ObjectSid).IsUnique();
        builder.HasIndex(e => e.NormalizedDomainUsername);

        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.HomeSiteId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class UserRoleAssignmentConfiguration : IEntityTypeConfiguration<UserRoleAssignment>
{
    public void Configure(EntityTypeBuilder<UserRoleAssignment> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();

        builder.Property(e => e.Role)
            .HasConversion<string>()
            .HasMaxLength(ConfigurationExtensions.EnumMaxLength)
            .IsRequired();

        // One assignment per user/role/site. SiteId is NULL for GlobalAdmin – the provider must treat NULLs as equal
        // here (PostgreSQL: NULLS NOT DISTINCT, applied in Persistence/PostgreSql).
        builder.HasIndex(e => new { e.UserId, e.Role, e.SiteId }).IsUnique();
        builder.HasIndex(e => e.SiteId);

        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RoleGroupMappingConfiguration : IEntityTypeConfiguration<RoleGroupMapping>
{
    public void Configure(EntityTypeBuilder<RoleGroupMapping> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();

        builder.Property(e => e.GroupName).HasMaxLength(RoleGroupMapping.GroupNameMaxLength).IsRequired();
        builder.Property(e => e.NormalizedGroupName).HasMaxLength(RoleGroupMapping.GroupNameMaxLength).IsRequired();
        builder.Property(e => e.Role)
            .HasConversion<string>()
            .HasMaxLength(ConfigurationExtensions.EnumMaxLength)
            .IsRequired();

        // One mapping per group/role/site; SiteId is NULL for GlobalAdmin (NULLS NOT DISTINCT in Persistence/PostgreSql).
        builder.HasIndex(e => new { e.NormalizedGroupName, e.Role, e.SiteId }).IsUnique();
        builder.HasIndex(e => e.SiteId);

        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SiteAccessGrantConfiguration : IEntityTypeConfiguration<SiteAccessGrant>
{
    public void Configure(EntityTypeBuilder<SiteAccessGrant> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();

        builder.Property(e => e.GroupName).HasMaxLength(RoleGroupMapping.GroupNameMaxLength);
        builder.Property(e => e.NormalizedGroupName).HasMaxLength(RoleGroupMapping.GroupNameMaxLength);

        // One grant per site and user, and per site and group (T17k). Exactly one of UserId/NormalizedGroupName is set
        // (domain); PostgreSQL treats the NULL of the other kind as distinct, so both indexes stay plain unique indexes.
        builder.HasIndex(e => new { e.SiteId, e.UserId }).IsUnique();
        builder.HasIndex(e => new { e.SiteId, e.NormalizedGroupName }).IsUnique();
        builder.HasIndex(e => e.UserId);
        builder.HasIndex(e => e.NormalizedGroupName);

        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TeamConfiguration : IEntityTypeConfiguration<Team>
{
    public void Configure(EntityTypeBuilder<Team> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();

        builder.Property(e => e.Name).HasMaxLength(Team.NameMaxLength);

        builder.HasIndex(e => e.SiteId);
        builder.HasIndex(e => e.ManagerUserId);

        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.ManagerUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TeamMemberConfiguration : IEntityTypeConfiguration<TeamMember>
{
    public void Configure(EntityTypeBuilder<TeamMember> builder)
    {
        builder.HasEntityKey();
        builder.HasAuditableStamps();

        builder.Property(e => e.GroupName).HasMaxLength(RoleGroupMapping.GroupNameMaxLength);
        builder.Property(e => e.NormalizedGroupName).HasMaxLength(RoleGroupMapping.GroupNameMaxLength);

        // One row per team and user, and per team and group (T27). Exactly one of UserId/NormalizedGroupName is set
        // (domain + check constraint); the NULL of the other kind is distinct, so both stay plain unique indexes.
        builder.HasIndex(e => new { e.TeamId, e.UserId }).IsUnique();
        builder.HasIndex(e => new { e.TeamId, e.NormalizedGroupName }).IsUnique();
        builder.HasIndex(e => new { e.SiteId, e.UserId });
        builder.HasIndex(e => e.UserId);

        // Removing a team removes its members (the service deletes them tracked, so each removal is audited).
        builder.HasOne<Team>().WithMany().HasForeignKey(e => e.TeamId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Site>().WithMany().HasForeignKey(e => e.SiteId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
