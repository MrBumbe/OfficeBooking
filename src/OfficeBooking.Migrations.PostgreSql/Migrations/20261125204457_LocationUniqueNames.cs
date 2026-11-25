using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class LocationUniqueNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_buildings_site_id",
                table: "buildings");

            migrationBuilder.CreateIndex(
                name: "ix_sites_name",
                table: "sites",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_buildings_site_id_name",
                table: "buildings",
                columns: new[] { "site_id", "name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sites_name",
                table: "sites");

            migrationBuilder.DropIndex(
                name: "ix_buildings_site_id_name",
                table: "buildings");

            migrationBuilder.CreateIndex(
                name: "ix_buildings_site_id",
                table: "buildings",
                column: "site_id");
        }
    }
}
