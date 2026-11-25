using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class FloorAreaUniqueNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_floors_building_id",
                table: "floors");

            migrationBuilder.DropIndex(
                name: "ix_areas_floor_id",
                table: "areas");

            migrationBuilder.CreateIndex(
                name: "ix_floors_building_id_name",
                table: "floors",
                columns: new[] { "building_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_areas_floor_id_name",
                table: "areas",
                columns: new[] { "floor_id", "name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_floors_building_id_name",
                table: "floors");

            migrationBuilder.DropIndex(
                name: "ix_areas_floor_id_name",
                table: "areas");

            migrationBuilder.CreateIndex(
                name: "ix_floors_building_id",
                table: "floors",
                column: "building_id");

            migrationBuilder.CreateIndex(
                name: "ix_areas_floor_id",
                table: "areas",
                column: "floor_id");
        }
    }
}
