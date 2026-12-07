# CLAUDE.md – Working agreement

Desk booking web app: ASP.NET Core (.NET 10), EF Core, PostgreSQL, Razor Pages + Bootstrap 5,
IIS + Windows Authentication, multi-site. The project is **under development** – requirements will be
extended over time.

- Communicate with the product owner in **Swedish**; write all code, comments, docs, commit messages
  and DB schema in **English**.
- Ask when a requirement is genuinely ambiguous; record the answer in `docs/DECISIONS.md`.

## Start of every session (context is cleared between tasks)

1. Read `TODO.md` → pick the first unchecked task whose dependencies are done (or the one the user names).
2. Read `.local/SESSION.md` (git-ignored) for local environment facts and handover notes from the
   previous session. If `.local/` is missing, recreate it from the template in "Sensitive data" below
   and ask the user for anything missing.
3. Read only the docs relevant to the task: `docs/ARCHITECTURE.md`, `docs/DECISIONS.md`,
   `docs/SECURITY.md`, `docs/TESTING.md`, `docs/REQUIREMENTS.md`.
4. Mark the task `[~]` in `TODO.md` while working.

## Definition of Done (every task)

1. Code builds with **zero warnings** (`dotnet build`), all tests pass (`dotnet test`).
2. New logic has tests (see `docs/TESTING.md`); authorization rules have allowed + forbidden tests.
3. **Verify it actually works**: run the app and exercise the feature. For UI tasks, drive the GUI
   (Playwright/browser), take desktop + mobile screenshots into `screenshots/` (git-ignored), check for
   browser console errors, and fix what looks wrong.
4. Walk the checklist in `docs/SECURITY.md` §10.
5. **Changelog:** a user-visible change or fix adds a line under `## [Unreleased]` in `CHANGELOG.md` (Keep a
   Changelog groups: Added / Changed / Deprecated / Removed / Fixed / Security; written for users and admins, English,
   no vulnerability details). Cutting a release = move those lines to `## [X.Y.Z] - YYYY-MM-DD` before tagging
   (`docs/DEVELOPMENT.md` → CI and releases, ADR-072).
6. Update docs touched by the change (`ARCHITECTURE.md`, `DECISIONS.md` for new decisions,
   `docs/DEVELOPMENT.md` for run instructions, `docs/DATABASE.md` for schema changes).
   **Keep `README.md` current**: it is the public front page – add/adjust a highlight for a new user-visible
   feature, and retake a screenshot in `docs/images/` when its page changes noticeably (fictional data only –
   `./.local/readme-screenshots/take.ps1 [-Only <name>]`, see `docs/DEVELOPMENT.md` → Screenshots). Keep it short and scannable; details belong in `docs/`, linked
   from the README.
7. Tick the task `[x]` in `TODO.md` (add follow-up tasks discovered on the way).
8. Update `.local/SESSION.md` handover notes (what was done, anything the next task needs, local state
   like running containers, ports, user-secrets keys set).
9. Review `git diff --cached` for secrets / personal data, then **commit** (one commit per task, more is fine):
   `T0x: <short summary>` + body with bullet points + attribution trailer.
10. Tell the user in Swedish: what was done, how it was verified, anything they must do, the next task.
   The user will then typically run `/clear`.

## Sensitive data – rules

- **Never commit** personal data (real names, e-mail addresses, usernames), domain/server names,
  passwords, connection strings with credentials, certificates. Use placeholders:
  `DOMAIN\jdoe`, `Jane Doe`, `jane.doe@company.example`, `Site Alpha`.
- Anything sensitive that must survive between sessions goes in **`.local/`** (git-ignored):
  - `.local/SESSION.md` – handover notes + local environment facts (ports, container names,
    which user-secrets are set, real AD domain/group names if provided by the user).
  - `.local/dev.env` – Docker Compose credentials for the dev database.
  - Keep it current: prune stale info, add what the next task needs.
- App secrets for development: `dotnet user-secrets` on the Web project (stored outside the repo).

## Architecture rules (summary – details in docs/ARCHITECTURE.md)

- Dependency rule: `Web → Application → Domain`; `Infrastructure → Application`. Web references
  Infrastructure only for DI registration.
- No hardcoded sites/buildings/desks/policies – everything comes from the database / admin pages.
- Store timestamps as UTC `timestamptz`; convert with the **site's** time zone in the UI. Use `IClock`.
- Booking overlap is enforced by DB exclusion constraints **and** an app pre-check.
- PostgreSQL only for now, but keep it portable to SQL Server (ADR-019): provider-specific code only in
  `Infrastructure/Persistence/<Provider>/` + the provider's migrations assembly.
- Audited entities must be changed through tracked EF changes – **no `ExecuteUpdate`/`ExecuteDelete`** on them.
- Bookings are never deleted; location entities are deactivated once referenced.
- Every admin query is filtered through `IAccessScope`; site id for authorization is read from the DB, not the form.
- Logging: `ILogger<T>` with message templates (no string interpolation), scope with `Module`/`Action`.
  Business rule failures → Warning; unexpected exceptions → Error with exception object.
- Front-end libraries vendored in `wwwroot/lib` (no CDNs).
- Packages: versions only in `Directory.Packages.props`.

## Commands

```powershell
dotnet build
dotnet test
dotnet run --project src/OfficeBooking.Web          # dev server
./scripts/dev-db.ps1 up|down|reset|psql|status      # local PostgreSQL in Docker
dotnet tool restore                                  # dotnet-ef (local tool manifest)
dotnet ef migrations add <Name> -p src/OfficeBooking.Migrations.PostgreSql -s src/OfficeBooking.Web -o Migrations
```

## Environment notes

- Dev machine: Windows 11, .NET SDK 10 + 8 installed, Docker Desktop available, no local PostgreSQL.
- The dev machine may not be domain-joined → use `DevImpersonation` (Development/Testing only) to test roles.
- **Lab environment** (from T08b): a shared, domain-joined IIS + PostgreSQL lab used for real Windows Auth
  testing. Access recipe, inventory and isolation rules are in `.local/LAB.md` (git-ignored). The lab also
  hosts **another project** – only touch resources prefixed/named for OfficeBooking; read-only checks of
  anything else. Ask the owner before snapshots, reboots or changes to shared config.
- Git identity for this repo is set locally to an anonymous noreply address – don't change it.
