using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class SiteAccessGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "site_access_grants",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    group_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    normalized_group_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    last_day = table.Column<DateOnly>(type: "date", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    modified_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_site_access_grants", x => x.id);
                    table.ForeignKey(
                        name: "fk_site_access_grants_sites_site_id",
                        column: x => x.site_id,
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_site_access_grants_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_site_access_grants_normalized_group_name",
                table: "site_access_grants",
                column: "normalized_group_name");

            migrationBuilder.CreateIndex(
                name: "ix_site_access_grants_site_id_normalized_group_name",
                table: "site_access_grants",
                columns: new[] { "site_id", "normalized_group_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_site_access_grants_site_id_user_id",
                table: "site_access_grants",
                columns: new[] { "site_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_site_access_grants_user_id",
                table: "site_access_grants",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "site_access_grants");
        }
    }
}
