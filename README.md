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
dotnet test                                    # unit + integration tests (Docker must run – Testcontainers)
dotnet run --project src/OfficeBooking.Web     # http://localhost:5094 (https profile: https://localhost:7296)
```

In Development the app applies pending EF Core migrations at startup and seeds fictional data into an empty
database (2 sites, 40 desks, test users `DOMAIN	est.*`) – see [docs/DATABASE.md](docs/DATABASE.md).
`./scripts/dev-db.ps1 reset` gives you a fresh database that is re-seeded on the next start.

Schema changes:

```powershell
dotnet tool restore     # once: installs dotnet-ef from dotnet-tools.json
dotnet ef migrations add <Name> -p src/OfficeBooking.Migrations.PostgreSql -s src/OfficeBooking.Web -o Migrations
```

UI design system: `http://localhost:5094/Dev/StyleGuide` (Development/Testing only). Front-end libraries are
vendored in `src/OfficeBooking.Web/wwwroot/lib` (versions in its README) – no CDN.

Health check: `GET /health` returns JSON with overall status and one entry per check (`database`);
HTTP 200 when healthy, 503 when unhealthy. Error details are only written to the log.

## Repository conventions

- SDK pinned in `global.json` (.NET 10, roll forward to latest feature band).
- Shared build settings in `Directory.Build.props` (net10.0, nullable, analyzers, warnings as errors).
- NuGet versions only in `Directory.Packages.props` (central package management) – `PackageReference`
  items in project files carry no `Version`.
- Code style in `.editorconfig` (enforced at build time).
