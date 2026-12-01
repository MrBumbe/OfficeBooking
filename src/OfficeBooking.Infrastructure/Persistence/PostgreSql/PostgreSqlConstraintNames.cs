namespace OfficeBooking.Infrastructure.Persistence.PostgreSql;

/// <summary>
/// Names of PostgreSQL constraints created by raw SQL in migrations (they are not part of the EF model).
/// Must match <c>OfficeBooking.Migrations.PostgreSql</c>; integration tests verify they exist.
/// </summary>
public static class PostgreSqlConstraintNames
{
    /// <summary>No two active bookings of the same desk may overlap.</summary>
    public const string BookingDeskOverlap = "ex_bookings_desk_overlap";

    /// <summary>No user may hold two overlapping active bookings (always on – product owner 2026-11-24).</summary>
    public const string BookingUserOverlap = "ex_bookings_user_overlap";

    public const string BookingInterval = "ck_bookings_interval";

    public const string UserRoleAssignmentScope = "ck_user_role_assignments_scope";

    public const string RoleGroupMappingScope = "ck_role_group_mappings_scope";

    public const string DeskCapacity = "ck_desks_capacity";

    /// <summary>A team member is either a user or an AD group (T27).</summary>
    public const string TeamMemberKind = "ck_team_members_kind";

    /// <summary>A desk shape on a floor plan has both sides or none (T17g).</summary>
    public const string FloorPlanDeskShape = "ck_floor_plan_desks_shape";
}
