# Development guide

How to build, run and test OfficeBooking locally. For a short overview of the product see the
[README](../README.md); for production installs see [DEPLOYMENT.md](DEPLOYMENT.md).

## Prerequisites (development)

- .NET SDK 10
- Docker Desktop (local PostgreSQL + Testcontainers)
- Windows (for Negotiate/Windows Authentication; dev impersonation available otherwise)
- Node.js (only for `scripts/screenshot.ps1` – visual review screenshots, see [TESTING.md](TESTING.md))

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
database (2 sites, 40 desks, test users `DOMAIN\test.*`) – see [DATABASE.md](DATABASE.md).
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
[DEPLOYMENT.md → Monthly report e-mail (SMTP)](DEPLOYMENT.md#12-monthly-report-e-mail-smtp).
`GET /Dev/Throw` (Development/Testing) throws a test exception; in Development the developer exception page is shown,
in other environments the friendly `/Error` page with the correlation id that is stored with the log entry:

```powershell
./scripts/dev-db.ps1 psql   # then: select timestamp, level, module, action, username, message from system_logs order by id desc limit 20;
```

## Repository conventions

- SDK pinned in `global.json` (.NET 10, roll forward to latest feature band).
- Shared build settings in `Directory.Build.props` (net10.0, nullable, analyzers, warnings as errors).
- NuGet versions only in `Directory.Packages.props` (central package management) – `PackageReference`
  items in project files carry no `Version`.
- Code style in `.editorconfig` (enforced at build time).

## CI and releases

- `.github/workflows/ci.yml` builds and runs **all** tests (incl. E2E with Playwright Chromium) on Linux for every push
  to `main` and every pull request.
- **Release** = a tag `vX.Y.Z` on a commit in `main` (semantic versioning; raise the major version when an update needs
  the server admin – new required setting, manual step). `.github/workflows/release.yml` runs the tests, builds
  `OfficeBooking-X.Y.Z.zip` with `deploy/New-OfficeBookingPackage.ps1 -Version X.Y.Z` on Windows and publishes a GitHub
  Release with the zip, its `.sha256` and a build provenance attestation. Servers update from these releases (ADR-064,
  [DEPLOYMENT.md](DEPLOYMENT.md)).

  Before tagging, move the `[Unreleased]` entries of `CHANGELOG.md` to `## [X.Y.Z] - YYYY-MM-DD` (today's date) and
  commit that to `main`. The workflow refuses a stable tag without a dated section or with entries left under
  `[Unreleased]` (`deploy/Get-ReleaseNotes.ps1`, ADR-072).

  ```powershell
  git tag v1.4.0          # on an up-to-date main
  git push origin v1.4.0  # -> Actions "Release"; a failed run creates no release (fix, delete the tag, tag again)
  ```

  `vX.Y.Z-rc.1` makes a pre-release (never installed automatically). The release notes are the version's
  `CHANGELOG.md` section (a pre-release uses the `[Unreleased]` entries).
- **Changelog** (`CHANGELOG.md`, [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), ADR-072): every
  user-visible change adds a line under `[Unreleased]` in the same commit – Added / Changed / Deprecated / Removed /
  Fixed / Security, written for users and admins (no internal refactorings; Security without vulnerability details).
  The file is embedded in the web assembly and shown at `/Changelog` (footer version link), so a server lists only what
  its build contains; stable releases hide `[Unreleased]`. `ChangelogTests.RepositoryChangelog_FollowsTheFormat` checks
  the file.
- GitHub rulesets: **Protect main** (no deletion, no force push) and **Protect release tags** (`v*` tags can only be
  created, moved or deleted by repository admins – deleting a tag of a failed run is such an admin action).
  Check a release: `gh release download vX.Y.Z`, `sha256sum -c OfficeBooking-X.Y.Z.zip.sha256`,
  `gh attestation verify OfficeBooking-X.Y.Z.zip -R <owner>/OfficeBooking`.
- Local package without a tag: `./deploy/New-OfficeBookingPackage.ps1` (version `0.0.0-dev`).

## Penetration test targets

`./scripts/pentest-env.ps1 up|down|reset|status` starts two local targets for the penetration test (T36) from one
Release publish, each with its own database in the dev container – see [PENTEST.md §3](PENTEST.md#3-targets).
They reach the database through a Unix socket relay (`scripts/pentest/db-relay.ps1`, ADR-068), not the published port.
`./scripts/pentest/measure-target.ps1` checks response times (sequential + parallel) and warms the connection pool.

## Screenshots

- Visual review: `./scripts/screenshot.ps1` (desktop + mobile, console-error check) – see [TESTING.md](TESTING.md).
  Against a deployed server with a real AD account: `./scripts/screenshot.ps1 -BaseUrl https://<host>
  -Credential (Get-Credential) [-HostMap '<host>=127.0.0.1:<tunnel port>']`.
- README images live in [`docs/images/`](images/) (committed). They must show **fictional data only** – never a real
  name, username, domain or server. They are taken from a copy of the dev database (`officebooking_demo`, created with
  `CREATE DATABASE ... TEMPLATE officebooking`) with fictional people and bookings added, a 1280×860 viewport at 1.5×
  scale (mobile: 390×844 at 2×), and the development-only impersonation banner and environment badge hidden.
  Retake an image when the page it shows changes noticeably; keep the file names so the README links stay valid.
- The maintainer's helper for this lives in the git-ignored `.local/readme-screenshots/` (`take.ps1` recreates the
  demo database, starts the app, writes all images to `docs/images/` and stops the app;
  `-Only <name>,<name>` retakes single images, `-OutDir` writes elsewhere for a dry run).
