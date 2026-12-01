using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class PowerUserRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_user_role_assignments_scope",
                table: "user_role_assignments");

            migrationBuilder.DropCheckConstraint(
                name: "ck_role_group_mappings_scope",
                table: "role_group_mappings");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_role_assignments_scope",
                table: "user_role_assignments",
                sql: "(role = 'GlobalAdmin' AND site_id IS NULL) OR (role IN ('SiteAdmin', 'SiteManager', 'PowerUser') AND site_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_role_group_mappings_scope",
                table: "role_group_mappings",
                sql: "(role = 'GlobalAdmin' AND site_id IS NULL) OR (role IN ('SiteAdmin', 'SiteManager', 'PowerUser') AND site_id IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_user_role_assignments_scope",
                table: "user_role_assignments");

            migrationBuilder.DropCheckConstraint(
                name: "ck_role_group_mappings_scope",
                table: "role_group_mappings");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_role_assignments_scope",
                table: "user_role_assignments",
                sql: "(role = 'GlobalAdmin' AND site_id IS NULL) OR (role IN ('SiteAdmin', 'SiteManager') AND site_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_role_group_mappings_scope",
                table: "role_group_mappings",
                sql: "(role = 'GlobalAdmin' AND site_id IS NULL) OR (role IN ('SiteAdmin', 'SiteManager') AND site_id IS NOT NULL)");
        }
    }
}
