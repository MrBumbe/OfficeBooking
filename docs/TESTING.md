# Testing Strategy

| Level | Project | Tooling | What |
|-------|---------|---------|------|
| Unit | `OfficeBooking.Domain.Tests`, `OfficeBooking.Application.Tests` | xUnit, FluentAssertions-style asserts (or Shouldly), fakes | Invariants, policy evaluation, services with in-memory fakes |
| Integration | `OfficeBooking.Integration.Tests` | `WebApplicationFactory`, Testcontainers PostgreSQL | Migrations, constraints (23P01), authZ per role, audit, logging sink, page handlers |
| E2E / GUI | `OfficeBooking.E2E.Tests` | Playwright for .NET, Kestrel, Testcontainers | Main user journeys in a real (headless) browser against the app in `Testing` env (ADR-058) |
| Manual GUI check | `scripts/screenshot.ps1` | Playwright (`playwright-core` + installed Edge) | Screenshots desktop (1440×900) + mobile (390×844) for visual review each UI task; fails on console errors |

## Rules

- **Never** use the EF InMemory provider for integration tests – PostgreSQL-specific behavior
  (exclusion constraints, jsonb, timestamptz) must be tested against real PostgreSQL (Testcontainers).
- Every authorization rule: one allowed test + one forbidden test.
- Tests use fictional data only (`Site Alpha`, `DOMAIN\test.user1`) – never real names.
- Time-dependent code uses `IClock`; tests use a fixed/fake clock.
- GUI tasks: run the app, drive the flow (Playwright or browser automation), capture screenshots to the
  git-ignored `screenshots/` folder, check for console errors, and review at desktop + mobile widths.

## Integration test database

- `PostgresWebApplicationFactory` (collection `Database`) starts one `postgres:17-alpine` container per test run and
  boots the app in `Testing` with `Database:MigrateAtStartup` + `Database:SeedDevData` – the same startup path as
  Development, so the seeded fictional data (Site Alpha/Beta, `DOMAIN\test.*` users) is available.
- Tests share that database: create your own data with `Fixtures/TestData` (unique codes/SIDs, bookings in 2031) and
  never assume empty tables or delete seeded rows.
- `factory.CreateDbContext()` returns a scope + `AppDbContext`; use separate scopes to simulate concurrent users.
- `TestData.AddUser` names users `DOMAIN\zz.test.<suffix>` so they sort after the seeded `DOMAIN\test.*` accounts (lists
  capped by name, e.g. the dev user switcher, keep showing the seeded users).
- Service-level tests as a given user (T14): `Fixtures/BookingActor.Act(factory, user, clock, roleClaims)` sets an
  `HttpContext` with the user's app claims on `IHttpContextAccessor` (real access scope, audit actor, correlation id, log
  enricher) and builds the service with a `FakeClock`. Call it synchronously in the flow that uses it; for parallel
  callers create one per task (`Bookings/BookingServiceTests` – concurrent double booking, a race lost at the database
  made deterministic with an uncommitted conflicting insert in a second transaction).
  `actor.Create<T>()` builds another application service (e.g. `DeskAvailabilityQueries`) in the same scope and clock.
- Page tests that book through the UI (`Web/BookingPageTests`) use the real clock: create a site with its own open
  policy and use dates relative to today in the site's time zone.
- Tests that need a broken or different configuration build their own `WebApplicationFactory` and switch off
  migrate/seed.
- Logging (T08): the fixture writes the rolling file to `factory.LogDirectory` (temp, deleted after the run) and flushes
  the database sink every 200 ms; `Logging/SystemLogTests` poll `system_logs` / the file until the entry appears.
  `GET /Dev/Throw` forces an unhandled exception; the error page shows the correlation id to look up. Override `Serilog:*`
  keys with `ConfigureAppConfiguration(AddInMemoryCollection(...))`, **not** `UseSetting` – `UseSetting` gives parent keys
  such as `Serilog:WriteTo:File` an empty value, which Serilog reads as a blank sink name.

## E2E tests (Playwright for .NET)

- `E2EAppFactory` (collection `E2E`) runs the real app on Kestrel – HTTPS on a random loopback port with a per-run
  self-signed certificate – in `Testing` with its own PostgreSQL container (migrated + seeded, like the integration
  fixture), and launches one browser for the run.
- `await using var session = await app.NewSessionAsync(Users.GlobalAdmin, E2ESettings.Mobile);` → a fresh browser context
  signed in through the DevImpersonation header (viewport desktop 1440×900 by default). Use seeded accounts (`Users.*`)
  or create your own data with `TestData` (`app.CreateDbScope(out var db)`), like the integration tests.
- End every test with `session.AssertNoConsoleErrors()` – it fails on console errors, uncaught script errors and failed
  sub-resources; pass the page's own intended status (`AssertNoConsoleErrors(403)`). Confirm dialogs (`data-confirm`)
  are accepted automatically and recorded in `session.Dialogs`.
- Use `data-testid` / form-id selectors and Playwright's auto-waiting `Expect(...)` assertions; no fixed sleeps (the
  system log test polls because the database sink writes in batches).
- Covered: book + cancel (desktop and mobile), a desk booked by someone else, regular user denied admin pages, site
  admin scope, global admin site create/edit/building/deactivate, logs portal (error reference → log entry → exception).
  Rules and edge cases belong in integration tests.

Browser: on Windows the installed **Edge** is used (`msedge` channel, nothing to download). Environment variables:

```powershell
$env:E2E_HEADED = '1'; $env:E2E_SLOWMO = '300'          # watch the tests run
$env:E2E_BROWSER_CHANNEL = 'chrome'                     # installed Chrome instead of Edge
$env:E2E_BROWSER_CHANNEL = 'chromium'                   # Playwright's Chromium (default on Linux/macOS) – install once:
pwsh tests/OfficeBooking.E2E.Tests/bin/Debug/net10.0/playwright.ps1 install chromium
dotnet test tests/OfficeBooking.E2E.Tests               # E2E only (~20 s incl. container start)
```

## Screenshots (visual review)

```powershell
dotnet run --project src/OfficeBooking.Web                    # in a second terminal
./scripts/screenshot.ps1                                      # default page set -> screenshots/<name>-desktop|mobile.png
./scripts/screenshot.ps1 -Pages 'home=/','styleguide=/Dev/StyleGuide' -Channel chrome -Headed
```

Needs Node.js; the first run installs `playwright-core` from `scripts/screenshot/package-lock.json`. Exit code 1 when a
page logs a console error or a sub-resource (CSS/JS/font) fails; a page's own intended 404/403 status is ignored.
`/Dev/StyleGuide` shows every shared component and can post a demo status message (toast).

## Scale & performance check (T25)

```powershell
./scripts/perf-db.ps1 reset                         # separate DB officebooking_perf: 5 sites, 2,000 desks, 5,000 users, ~1 year of bookings
./scripts/perf-db.ps1 env | Invoke-Expression        # point the app at it (no dev seed, generated fake AD accounts)
dotnet run -c Release --project src/OfficeBooking.Web
./scripts/perf/measure.ps1 [-Filter dashboard] [-Runs 10] [-CsvPath screenshots/perf.csv]
./scripts/perf-db.ps1 drop
```

Method, results and findings: [PERFORMANCE.md](PERFORMANCE.md). `$env:Directory__FakeGroupMemberLookupDelay = '00:00:01.5'`
simulates a slow AD group query.

## Running

```powershell
dotnet test                                   # all unit + integration + E2E tests (Docker must run)
dotnet test --filter "Category!=Integration&Category!=E2E"  # fast unit tests only
dotnet test --filter "Category!=E2E"          # everything except the browser tests
```

Server scripts (`deploy/*.ps1`, Windows PowerShell 5.1): unit tests of the updater's helpers with the in-box Pester 3.4
(also run by CI on Windows, which first parses every deploy script):

```powershell
powershell -NoProfile -Command "Invoke-Pester deploy/tests"
```

The server flow itself (IIS, pg_dump, rollback) needs a real server – lab check (TODO T35d).

Authentication in tests: integration and E2E tests run in the `Testing` environment with `DevImpersonation` enabled
(see SECURITY.md §2) and `DevImpersonation:DefaultUser = DOMAIN\test.user1`, so every client is signed in as that seeded
user. Switch user per client with the header `X-Dev-Impersonate: DOMAIN\test.globaladmin`. To simulate a real Windows
principal (first sign-in of an account not in the database, or any environment incl. Production) use
`builder.UseTestWindowsAuthentication()` + `client.SignInAs(sid, name)` (`Fixtures/TestAuthentication`). The fixture uses
`Directory:Provider = Fake` (`test.newhire` is in the fake directory but not seeded) and adds a test-only
`IConnectionItemsFeature`, because the Negotiate handler needs one and TestServer has no connections.
