using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class SiteShowDeskLabelsOnPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "show_desk_labels_on_plan",
                table: "sites",
                type: "boolean",
                nullable: false,
                defaultValue: false); // owner decision 2026-11-26: desk codes hidden on the plan unless a Site Admin turns them on
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "show_desk_labels_on_plan",
                table: "sites");
        }
    }
}
