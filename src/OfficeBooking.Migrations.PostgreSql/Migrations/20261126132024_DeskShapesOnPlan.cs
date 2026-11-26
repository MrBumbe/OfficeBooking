using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class DeskShapesOnPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "plan_desk_fill",
                table: "sites",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Translucent"); // T17g: existing sites keep the readable default (status colour over the drawing)

            migrationBuilder.AddColumn<double>(
                name: "height",
                table: "floor_plan_desks",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "rotation",
                table: "floor_plan_desks",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "width",
                table: "floor_plan_desks",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_floor_plan_desks_shape",
                table: "floor_plan_desks",
                sql: "(width IS NULL) = (height IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_floor_plan_desks_shape",
                table: "floor_plan_desks");

            migrationBuilder.DropColumn(
                name: "plan_desk_fill",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "height",
                table: "floor_plan_desks");

            migrationBuilder.DropColumn(
                name: "rotation",
                table: "floor_plan_desks");

            migrationBuilder.DropColumn(
                name: "width",
                table: "floor_plan_desks");
        }
    }
}
