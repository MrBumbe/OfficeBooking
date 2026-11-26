using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class SiteManagerRoleAndGroupMappings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_user_role_assignments_scope",
                table: "user_role_assignments");

            migrationBuilder.CreateTable(
                name: "role_group_mappings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    group_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    normalized_group_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    modified_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_role_group_mappings", x => x.id);
                    table.CheckConstraint("ck_role_group_mappings_scope", "(role = 'GlobalAdmin' AND site_id IS NULL) OR (role IN ('SiteAdmin', 'SiteManager') AND site_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_role_group_mappings_sites_site_id",
                        column: x => x.site_id,
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_role_assignments_scope",
                table: "user_role_assignments",
                sql: "(role = 'GlobalAdmin' AND site_id IS NULL) OR (role IN ('SiteAdmin', 'SiteManager') AND site_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_role_group_mappings_normalized_group_name_role_site_id",
                table: "role_group_mappings",
                columns: new[] { "normalized_group_name", "role", "site_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_role_group_mappings_site_id",
                table: "role_group_mappings",
                column: "site_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "role_group_mappings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_role_assignments_scope",
                table: "user_role_assignments");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_role_assignments_scope",
                table: "user_role_assignments",
                sql: "(role = 'GlobalAdmin' AND site_id IS NULL) OR (role = 'SiteAdmin' AND site_id IS NOT NULL)");
        }
    }
}
