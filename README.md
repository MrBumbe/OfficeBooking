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
| [docs/TESTING.md](docs/TESTING.md) | Test strategy and how to run tests |
| [TODO.md](TODO.md) | Task plan |
| [CLAUDE.md](CLAUDE.md) | Working agreement for AI-assisted development sessions |

## Prerequisites (development)

- .NET SDK 10
- Docker Desktop (local PostgreSQL + Testcontainers)
- Windows (for Negotiate/Windows Authentication; dev impersonation available otherwise)

## Getting started

```powershell
dotnet build                                   # zero warnings required (warnings are errors)
dotnet test                                    # unit + integration tests
dotnet run --project src/OfficeBooking.Web     # http://localhost:5094 (https profile: https://localhost:7296)
```

Health check: `GET /health` returns `200 Healthy`.

Database setup is added in T02.

## Repository conventions

- SDK pinned in `global.json` (.NET 10, roll forward to latest feature band).
- Shared build settings in `Directory.Build.props` (net10.0, nullable, analyzers, warnings as errors).
- NuGet versions only in `Directory.Packages.props` (central package management) – `PackageReference`
  items in project files carry no `Version`.
- Code style in `.editorconfig` (enforced at build time).
