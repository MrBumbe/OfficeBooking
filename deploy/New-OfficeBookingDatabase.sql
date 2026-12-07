-- Creates the OfficeBooking database and its two roles on PostgreSQL 15 or later (T24, ADR-014, ADR-028).
-- Run ONCE with psql as a superuser (or a role with CREATEROLE + CREATEDB that may administer the new roles):
--
--   psql -h <db host> -U postgres -d postgres -f New-OfficeBookingDatabase.sql
--        -v db=officebooking -v owner=officebooking -v app=officebooking_app
--
-- (one line; the -v values above are the defaults the installer expects - change them if you like). psql asks for
-- both passwords with \password, which encrypts them on the client: they never appear in the server log or in
-- this file. Afterwards add pg_hba.conf lines for the IIS server (see docs/DEPLOYMENT.md) and reload.
--
--   owner  owns the database and the schema; used ONLY by the migration bundle at deployment (DDL).
--   app    used by the running application: SELECT/INSERT/UPDATE/DELETE on the tables, no DDL. The migration
--          AppRoleLogTablePrivileges narrows this for the audit trail and the logs (append + retention delete only)
--          and the migration history (read only) - ADR-073.
--
-- The script stops at the first error (for example when a role already exists) and changes nothing else.

\set ON_ERROR_STOP on

\if :{?db}
\else
  \set db officebooking
\endif
\if :{?owner}
\else
  \set owner officebooking
\endif
\if :{?app}
\else
  \set app officebooking_app
\endif

\echo Creating roles :owner (migrations) and :app (application) and database :db

CREATE ROLE :"owner" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
CREATE ROLE :"app" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;

\echo Password for :owner
\password :owner
\echo Password for :app
\password :app

CREATE DATABASE :"db" OWNER :"owner" ENCODING 'UTF8' TEMPLATE template0;

-- Nobody but the two roles (and superusers) may connect.
REVOKE ALL ON DATABASE :"db" FROM PUBLIC;
GRANT CONNECT ON DATABASE :"db" TO :"app";

\connect :db

-- The owner role creates all objects (migrations); the app role may only use them.
ALTER SCHEMA public OWNER TO :"owner";
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO :"app";

-- Objects created later by the owner (every migration) are usable by the app role automatically.
ALTER DEFAULT PRIVILEGES FOR ROLE :"owner" IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO :"app";
ALTER DEFAULT PRIVILEGES FOR ROLE :"owner" IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO :"app";
ALTER DEFAULT PRIVILEGES FOR ROLE :"owner" IN SCHEMA public GRANT EXECUTE ON FUNCTIONS TO :"app";

\echo Done. Next: pg_hba.conf entries for the IIS server, then run Install-OfficeBooking.ps1 (it applies the migrations).
