using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.PostgreSql.Migrations
{
    /// <summary>
    /// T36j (PT-021, ADR-073): the audit trail and the database log are append-only for every role except the table
    /// owner (the migration account). The default privileges of <c>deploy/New-OfficeBookingDatabase.sql</c> give the
    /// app role SELECT/INSERT/UPDATE/DELETE on every table; this migration takes back what the app never needs:
    /// <list type="bullet">
    ///   <item><c>audit_entries</c>, <c>system_logs</c>: everything except SELECT, INSERT and DELETE (retention).</item>
    ///   <item><c>__ef_migrations_history</c>: everything except SELECT (only migrations write it).</item>
    /// </list>
    /// Works on existing installations whatever the app role is called (it revokes from every grantee other than the
    /// owner, PUBLIC included). A single-account installation (owner = app) keeps all rights. A later migration that
    /// recreates one of these tables must run <see cref="RevokeSql"/> again.
    /// </summary>
    public partial class AppRoleLogTablePrivileges : Migration
    {
        /// <summary>Idempotent: revokes the privileges listed above from every grantee except the table owner.</summary>
        public const string RevokeSql = """
            DO $$
            DECLARE
                grant_row record;
            BEGIN
                FOR grant_row IN
                    SELECT DISTINCT c.relname AS table_name, acl.privilege_type, acl.grantee
                    FROM pg_class c
                    JOIN pg_namespace n ON n.oid = c.relnamespace
                    CROSS JOIN LATERAL aclexplode(c.relacl) acl
                    WHERE n.nspname = current_schema()
                      AND c.relkind IN ('r', 'p')
                      AND acl.grantee <> c.relowner
                      AND (
                            (c.relname IN ('audit_entries', 'system_logs')
                                AND acl.privilege_type NOT IN ('SELECT', 'INSERT', 'DELETE'))
                         OR (c.relname = '__ef_migrations_history' AND acl.privilege_type <> 'SELECT'))
                LOOP
                    EXECUTE format('REVOKE %s ON TABLE %I FROM %s',
                        grant_row.privilege_type,
                        grant_row.table_name,
                        CASE WHEN grant_row.grantee = 0 THEN 'PUBLIC'
                             ELSE quote_ident(pg_get_userbyid(grant_row.grantee)) END);
                END LOOP;
            END
            $$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(RevokeSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo automatically: the app never needs the revoked privileges, and the role names are not
            // known here. Re-grant by hand if an older version must run against this database.
        }
    }
}
