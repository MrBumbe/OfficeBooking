# OfficeBooking

Enterprise desk booking web application for internal company use – multi-site, Active Directory
integrated (Windows Authentication), ASP.NET Core (.NET 10) + EF Core + PostgreSQL, hosted on IIS.

> **Status: under development.** See [TODO.md](TODO.md) for progress.

## Documentation

| Document | Purpose |
|----------|---------|
| [docs/REQUIREMENTS.md](docs/REQUIREMENTS.md) | Original product requirements |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Solution structure, layers, data model, auth, logging |
| [docs/DECISIONS.md](docs/DECISIONS.md) | Architecture decision records + open questions |
| [docs/SECURITY.md](docs/SECURITY.md) | Threat model, rules, per-task security checklist |
| [docs/DATABASE.md](docs/DATABASE.md) | Schema, ERD, constraints, migrations, seed data |
| [docs/TESTING.md](docs/TESTING.md) | Test strategy and how to run tests |
| [docs/PERFORMANCE.md](docs/PERFORMANCE.md) | Scale & performance check: large fictional data set, measured page times, findings |
| [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) | IIS deployment guide: requirements, AD/gMSA, database roles, install, updates, protecting the configuration, admin recovery, feature settings |
| [TODO.md](TODO.md) | Task plan |
| [CLAUDE.md](CLAUDE.md) | Working agreement for AI-assisted development sessions |

## Prerequisites (development)

- .NET SDK 10
- Docker Desktop (local PostgreSQL + Testcontainers)
- Windows (for Negotiate/Windows Authentication; dev impersonation available otherwise)
- Node.js (only for `scripts/screenshot.ps1` – visual review screenshots, see [docs/TESTING.md](docs/TESTING.md))

## Getting started

First time (and after a reboot) start the local database – requires Docker Desktop:

```powershell
./scripts/dev-db.ps1 up      # creates .local/dev.env (generated password), starts PostgreSQL 17,
                             # waits until healthy, stores ConnectionStrings:OfficeBooking in user-secrets
./scripts/dev-db.ps1 status  # | down (keeps data) | reset (deletes data) | psql | secrets
```

The dev database listens on `127.0.0.1:5442` (port configurable in `.local/dev.env`; template in
`deploy/dev.env.example`). Outside Development, set the connection string via the environment variable
`ConnectionStrings__OfficeBooking` – the app refuses to start without it.

```powershell
dotnet build                                   # zero warnings required (warnings are errors)
dotnet test                                    # unit + integration + E2E tests (Docker must run – Testcontainers;
                                               # E2E uses the installed Edge – see docs/TESTING.md)
dotnet run --project src/OfficeBooking.Web     # http://localhost:5094 (https profile: https://localhost:7296)
```

In Development the app applies pending EF Core migrations at startup and seeds fictional data into an empty
database (2 sites, 40 desks, test users `DOMAIN\test.*`) – see [docs/DATABASE.md](docs/DATABASE.md).
`./scripts/dev-db.ps1 reset` gives you a fresh database that is re-seeded on the next start.

Schema changes:

```powershell
dotnet tool restore     # once: installs dotnet-ef from dotnet-tools.json
dotnet ef migrations add <Name> -p src/OfficeBooking.Migrations.PostgreSql -s src/OfficeBooking.Web -o Migrations
```

Sign-in (T06): the browser signs in with your Windows account (Negotiate; Edge/Chrome do this silently for
`localhost`). A machine that is not domain-joined works too – the account is provisioned without directory data.
To test other roles use **development impersonation** (Development/Testing only, `DevImpersonation:Enabled`):
user menu → *Switch user* (`/Dev/Impersonate`) lists every user in the database; a red banner shows while it is
active. `DevImpersonation:DefaultUser` (e.g. `DOMAIN\test.user1`) signs every request in as that user. The app refuses
to start with impersonation enabled in any other environment. Screenshots as a seeded user:
`./scripts/screenshot.ps1 -Impersonate 'DOMAIN\test.globaladmin'`.

Roles (T07): seeded `DOMAIN\test.siteadmin.alpha` / `.beta` are Site Admins, `DOMAIN\test.globaladmin` is Global Admin
(DB assignment + fake AD group `OB-GlobalAdmins`). The Admin menu and `/Admin` are visible to admins only. Configuration
(section `Authorization`): `GlobalAdminGroups` (AD groups whose members are Global Admins) and `BootstrapGlobalAdmins`
(`DOMAIN\name` accounts that are Global Admin only while no Global Admin is assigned in the database – fresh installs).
Role changes take effect within `Identity:UserCacheDuration` (10 min) of the user's next request.

UI design system: `http://localhost:5094/Dev/StyleGuide` (Development/Testing only). Front-end libraries are
vendored in `src/OfficeBooking.Web/wwwroot/lib` (versions in its README) – no CDN.

Health check: `GET /health` returns JSON with overall status and one entry per check (`database`);
HTTP 200 when healthy, 503 when unhealthy. Error details are only written to the log.

Logging (T08): Serilog writes to the console, a daily rolling file (`logs/officebooking-YYYYMMDD.log` relative to the
working directory – `src/OfficeBooking.Web/logs/` with `dotnet run`; path, retention and levels in section `Serilog`)
and the `system_logs` table (section `SystemLogs`; Information and above, request summaries only from Warning).
Retention (T20): a daily cleanup (section `Retention`) deletes old `system_logs`/`audit_entries` rows and log files and
anonymises old guest names; Global Admins edit the periods under Administration → System settings.
Monthly report e-mail (T30): off by default. Users opt in on Administration → Monthly report; the server needs an SMTP
server. How to configure it (server file `appsettings.Email.json`, settings, typical setups, trying it locally):
[docs/DEPLOYMENT.md → Monthly report e-mail (SMTP)](docs/DEPLOYMENT.md#12-monthly-report-e-mail-smtp).
`GET /Dev/Throw` (Development/Testing) throws a test exception; in Development the developer exception page is shown,
in other environments the friendly `/Error` page with the correlation id that is stored with the log entry:

```powershell
./scripts/dev-db.ps1 psql   # then: select timestamp, level, module, action, username, message from system_logs order by id desc limit 20;
```

## Deployment (IIS)

```powershell
# once, by the DBA (psql as superuser): database, migration owner role, DML-only app role
psql -h db01.company.example -U postgres -d postgres -f deploy/New-OfficeBookingDatabase.sql
./deploy/New-OfficeBookingPackage.ps1   # -> artifacts/package.zip (app + efbundle.exe + installer)
# on the server, as administrator, from the unzipped package:
.\Install-OfficeBooking.ps1 -HostName officebooking.company.example -PfxPath .\officebooking.pfx `
    -DatabaseHost db01.company.example -AppDatabaseUser officebooking_app -MigrationDatabaseUser officebooking
```

The installer is idempotent (re-run it to update the app or change settings), asks for the passwords and the Global
Admin AD group(s), and writes `C:\inetpub\OfficeBooking\config\appsettings.Server.json` - see
[ADR-028](docs/DECISIONS.md) and the script's help (`Get-Help .\Install-OfficeBooking.ps1 -Full`). Requirements: IIS with
Windows Authentication, ASP.NET Core 10 Hosting Bundle, an `HTTP/<host>` SPN for Kerberos; optionally a gMSA as app pool
identity (`-AppPoolIdentity 'DOMAIN\svc-officebook$'`). The global default booking policy is created automatically on
the first start. Full guide: [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).
Optional features need their own settings on the server, e.g. the monthly report e-mail (SMTP) – see
[docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).
Screenshots against a deployed server with a real AD account: `./scripts/screenshot.ps1 -BaseUrl https://<host>
-Credential (Get-Credential) [-HostMap '<host>=127.0.0.1:<tunnel port>']`.

## Repository conventions

- SDK pinned in `global.json` (.NET 10, roll forward to latest feature band).
- Shared build settings in `Directory.Build.props` (net10.0, nullable, analyzers, warnings as errors).
- NuGet versions only in `Directory.Packages.props` (central package management) – `PackageReference`
  items in project files carry no `Version`.
- Code style in `.editorconfig` (enforced at build time).
