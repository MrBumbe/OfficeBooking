using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Integration;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Logging;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Domain.Bookings;

namespace OfficeBooking.Infrastructure.Persistence.PostgreSql;

/// <summary>
/// Applies the PostgreSQL-specific part of the model after the shared configurations (ADR-019):
/// <c>btree_gist</c>, <c>jsonb</c> columns, <c>xmin</c> row versions, NULLS NOT DISTINCT unique indexes and check
/// constraints. snake_case naming is enabled on the options builder (<see cref="PostgreSqlPersistence"/>).
/// The booking overlap exclusion constraints are created by raw SQL in the migration (EF cannot model them).
/// </summary>
#pragma warning disable EF1001 // RelationalModelCustomizer is the supported extension point; "internal" warning is for its dependencies.
internal sealed class PostgreSqlModelCustomizer(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies)
#pragma warning restore EF1001
{
    /// <summary>Global Admin has no site; the site roles (Site Admin, Site Manager, Power User) need one.</summary>
    private const string RoleScopeCheck =
        "(role = 'GlobalAdmin' AND site_id IS NULL) OR (role IN ('SiteAdmin', 'SiteManager', 'PowerUser') AND site_id IS NOT NULL)";

    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);

        modelBuilder.HasPostgresExtension("btree_gist");

        modelBuilder.Entity<AuditEntry>().Property(e => e.OldValues).HasColumnType("jsonb");
        modelBuilder.Entity<AuditEntry>().Property(e => e.NewValues).HasColumnType("jsonb");
        modelBuilder.Entity<SystemLog>().Property(e => e.Properties).HasColumnType("jsonb");
        modelBuilder.Entity<IntegrationOutboxMessage>().Property(e => e.Payload).HasColumnType("jsonb");

        modelBuilder.Entity<UserRoleAssignment>().HasIndex(e => new { e.UserId, e.Role, e.SiteId }).AreNullsDistinct(false);
        modelBuilder.Entity<RoleGroupMapping>().HasIndex(e => new { e.NormalizedGroupName, e.Role, e.SiteId }).AreNullsDistinct(false);
        modelBuilder.Entity<BookingPolicy>().HasIndex(e => e.SiteId).AreNullsDistinct(false);

        modelBuilder.Entity<Booking>().ToTable(t =>
            t.HasCheckConstraint(PostgreSqlConstraintNames.BookingInterval, "start_utc < end_utc"));
        modelBuilder.Entity<UserRoleAssignment>().ToTable(t => t.HasCheckConstraint(
            PostgreSqlConstraintNames.UserRoleAssignmentScope, RoleScopeCheck));
        modelBuilder.Entity<RoleGroupMapping>().ToTable(t => t.HasCheckConstraint(
            PostgreSqlConstraintNames.RoleGroupMappingScope, RoleScopeCheck));
        modelBuilder.Entity<Desk>().ToTable(t =>
            t.HasCheckConstraint(PostgreSqlConstraintNames.DeskCapacity, "capacity >= 1"));
        modelBuilder.Entity<TeamMember>().ToTable(t => t.HasCheckConstraint(
            PostgreSqlConstraintNames.TeamMemberKind, "(user_id IS NULL) <> (normalized_group_name IS NULL)"));
        modelBuilder.Entity<FloorPlanDesk>().ToTable(t =>
            t.HasCheckConstraint(PostgreSqlConstraintNames.FloorPlanDeskShape, "(width IS NULL) = (height IS NULL)"));

        // Optimistic concurrency via the system column xmin (no column is created; PostgreSQL maintains it).
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => ConcurrencyTokens.AppliesTo(t.ClrType)).ToList())
        {
            modelBuilder.Entity(entityType.ClrType)
                .Property<uint>(ConcurrencyTokens.PropertyName)
                .HasColumnName("xmin")
                .HasColumnType("xid")
                .IsRowVersion();
        }
    }
}
