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

*Filled in as tasks T01/T02 are completed.*
