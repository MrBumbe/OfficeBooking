using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class GuestBookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "guest_company",
                table: "bookings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "guest_name",
                table: "bookings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            // ADR-048: guest bookings are exempt from the per-user overlap rule – a host may hold several guest desks at
            // the same time. The desk overlap constraint is unchanged. Name kept (PostgreSqlConstraintNames).
            migrationBuilder.Sql("ALTER TABLE bookings DROP CONSTRAINT ex_bookings_user_overlap;");
            migrationBuilder.Sql(
                """
                ALTER TABLE bookings ADD CONSTRAINT ex_bookings_user_overlap
                    EXCLUDE USING gist (user_id WITH =, tstzrange(start_utc, end_utc, '[)') WITH &&)
                    WHERE (status = 'Active' AND guest_name IS NULL);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Fails while a host has overlapping active guest bookings – cancel them first.
            migrationBuilder.Sql("ALTER TABLE bookings DROP CONSTRAINT ex_bookings_user_overlap;");
            migrationBuilder.Sql(
                """
                ALTER TABLE bookings ADD CONSTRAINT ex_bookings_user_overlap
                    EXCLUDE USING gist (user_id WITH =, tstzrange(start_utc, end_utc, '[)') WITH &&)
                    WHERE (status = 'Active');
                """);

            migrationBuilder.DropColumn(
                name: "guest_company",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "guest_name",
                table: "bookings");
        }
    }
}
