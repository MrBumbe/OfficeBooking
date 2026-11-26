using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class FloorPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "floor_plans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    floor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    image_content_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    image_width = table.Column<int>(type: "integer", nullable: false),
                    image_height = table.Column<int>(type: "integer", nullable: false),
                    image_size_bytes = table.Column<int>(type: "integer", nullable: false),
                    image_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    layout_version = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    modified_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_floor_plans", x => x.id);
                    table.ForeignKey(
                        name: "fk_floor_plans_floors_floor_id",
                        column: x => x.floor_id,
                        principalTable: "floors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "floor_plan_areas",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    floor_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    area_id = table.Column<Guid>(type: "uuid", nullable: false),
                    x = table.Column<double>(type: "double precision", nullable: false),
                    y = table.Column<double>(type: "double precision", nullable: false),
                    width = table.Column<double>(type: "double precision", nullable: false),
                    height = table.Column<double>(type: "double precision", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_floor_plan_areas", x => x.id);
                    table.ForeignKey(
                        name: "fk_floor_plan_areas_areas_area_id",
                        column: x => x.area_id,
                        principalTable: "areas",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_floor_plan_areas_floor_plans_floor_plan_id",
                        column: x => x.floor_plan_id,
                        principalTable: "floor_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "floor_plan_desks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    floor_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    desk_id = table.Column<Guid>(type: "uuid", nullable: false),
                    x = table.Column<double>(type: "double precision", nullable: false),
                    y = table.Column<double>(type: "double precision", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_floor_plan_desks", x => x.id);
                    table.ForeignKey(
                        name: "fk_floor_plan_desks_desks_desk_id",
                        column: x => x.desk_id,
                        principalTable: "desks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_floor_plan_desks_floor_plans_floor_plan_id",
                        column: x => x.floor_plan_id,
                        principalTable: "floor_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "floor_plan_images",
                columns: table => new
                {
                    floor_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    data = table.Column<byte[]>(type: "bytea", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_floor_plan_images", x => x.floor_plan_id);
                    table.ForeignKey(
                        name: "fk_floor_plan_images_floor_plans_floor_plan_id",
                        column: x => x.floor_plan_id,
                        principalTable: "floor_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_floor_plan_areas_area_id",
                table: "floor_plan_areas",
                column: "area_id");

            migrationBuilder.CreateIndex(
                name: "ix_floor_plan_areas_floor_plan_id_area_id",
                table: "floor_plan_areas",
                columns: new[] { "floor_plan_id", "area_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_floor_plan_desks_desk_id",
                table: "floor_plan_desks",
                column: "desk_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_floor_plan_desks_floor_plan_id",
                table: "floor_plan_desks",
                column: "floor_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_floor_plans_floor_id",
                table: "floor_plans",
                column: "floor_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "floor_plan_areas");

            migrationBuilder.DropTable(
                name: "floor_plan_desks");

            migrationBuilder.DropTable(
                name: "floor_plan_images");

            migrationBuilder.DropTable(
                name: "floor_plans");
        }
    }
}
