using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class SiteShowBookedBy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "show_booked_by",
                table: "sites",
                type: "boolean",
                nullable: false,
                defaultValue: true); // owner decision 2026-11-26: names shown unless a Site Admin turns it off
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "show_booked_by",
                table: "sites");
        }
    }
}
