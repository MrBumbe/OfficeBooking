# Architecture Decision Log

Lightweight ADRs. Append new decisions at the bottom; never rewrite history – supersede instead
(`Status: Superseded by ADR-0xx`). Format: context → decision → consequences.

---

## ADR-001 – Target .NET 10 (LTS)
- **Date:** 2026-11-24 · **Status:** Accepted
- **Context:** Requirement says ".NET 8 or later". .NET 8 support ends Nov 2026; .NET 10 is LTS (until Nov 2028).
- **Decision:** Target `net10.0` for all projects.
- **Consequences:** IIS server needs the .NET 10 Hosting Bundle.

## ADR-002 – Clean Architecture with four projects
- **Date:** 2026-11-24 · **Status:** Accepted
- **Decision:** `Domain`, `Application`, `Infrastructure`, `Web` + test projects (see ARCHITECTURE §2).
  No generic repository over EF Core; the application layer uses an `IAppDbContext` abstraction
  and query projections.
- **Consequences:** Clear dependency rule, testable services; slightly more ceremony than a single project.

## ADR-003 – Server-rendered Razor Pages + Bootstrap 5, assets served locally
- **Date:** 2026-11-24 · **Status:** Accepted
- **Context:** Internal app, Windows Auth, small team, no SPA requirement.
- **Decision:** Razor Pages with Bootstrap 5 and Bootstrap Icons; light vanilla JS for interactivity;
  Chart.js for dashboard charts. All libraries vendored in `wwwroot/lib` (no CDN).
- **Consequences:** Simple deployment, works without internet. A JSON API `/api/v1` is added for
  future integrations, not as the UI backbone.

## ADR-004 – Bookings are time intervals governed by policies
- **Date:** 2026-11-24 · **Status:** Accepted (confirmed by product owner)
- **Decision:** Store `start_utc`/`end_utc` (`timestamptz`). A booking policy (global default with
  per-site override) decides which modes the UI offers: full day, half day (AM/PM), custom times.
  Overlap prevention is enforced by PostgreSQL exclusion constraints (`btree_gist`) plus an
  application-level pre-check for friendly errors.
- **Consequences:** Future-proof for check-in, meeting rooms and calendar sync. Requires the
  `btree_gist` extension (created by migration).

## ADR-005 – Site time zones; store UTC
- **Date:** 2026-11-24 · **Status:** Accepted
- **Decision:** Each `Site` has an IANA `TimeZoneId`. All timestamps stored UTC; UI renders in site time.
  Use `TimeZoneInfo.FindSystemTimeZoneById` (supports IANA on .NET 6+ with ICU on Windows).
- **Consequences:** "Full day" is computed in the site's local time and converted to UTC.

## ADR-006 – Local development database via Docker Compose
- **Date:** 2026-11-24 · **Status:** Accepted (confirmed by product owner)
- **Decision:** `deploy/docker-compose.dev.yml` runs PostgreSQL (version 17). Credentials live in the
  git-ignored `.local/dev.env`; the app reads its connection string from .NET user-secrets or
  environment variables. Integration tests use Testcontainers (fresh DB per test run).

## ADR-007 – Roles: AD groups for Global Admin + DB assignments
- **Date:** 2026-11-24 · **Status:** Accepted (confirmed by product owner)
- **Decision:** Global Admin is granted by configured AD group(s) **or** a DB assignment;
  Site Admin is assigned per site in the admin UI (`user_role_assignments`). A bootstrap list of
  usernames in configuration grants Global Admin so the first admin can log in on a fresh system.
- **Consequences:** No AD group sprawl per site; role changes for site admins don't need AD changes.

## ADR-008 – Users keyed by AD SID
- **Date:** 2026-11-24 · **Status:** Accepted
- **Decision:** `users.object_sid` is the unique stable identity; `domain_username` is stored and
  updated (it can change on rename). User rows are upserted on first request and refreshed from AD
  at most every N minutes (cached).

## ADR-009 – Logging with Serilog + own PostgreSQL sink
- **Date:** 2026-11-24 · **Status:** Accepted
- **Context:** Requirement: structured logging, stored in PostgreSQL, optional rolling files, no external platform.
- **Decision:** Serilog as the logging library (it is a library, not a platform) with `Serilog.Sinks.File`
  for rolling files and a small in-house batched sink writing to `system_logs` (avoids depending on
  poorly maintained third-party Postgres sinks and gives full control over columns).
- **Consequences:** We own ~150 lines of sink code; columns map 1:1 to the System Logs portal filters.

## ADR-010 – Audit via EF Core SaveChanges interceptor
- **Date:** 2026-11-24 · **Status:** Accepted
- **Decision:** Entities implementing `IAudited` are captured in `SaveChangesInterceptor`; old/new
  values serialized as `jsonb` and written in the same transaction as the change.
- **Consequences:** Audit can't be forgotten in individual services; bulk `ExecuteUpdate` calls bypass
  it and must therefore not be used for audited entities (documented in CLAUDE.md).

## ADR-011 – Soft delete for location hierarchy and desks
- **Date:** 2026-11-24 · **Status:** Accepted
- **Decision:** Sites/buildings/floors/areas/desks are deactivated (`is_active = false`) rather than
  deleted once referenced. Hard delete allowed only when no bookings exist. Bookings are never deleted.

## ADR-012 – Development impersonation (Development/Testing only)
- **Date:** 2026-11-24 · **Status:** Accepted
- **Context:** The dev machine is not necessarily domain-joined; we need to test User/SiteAdmin/GlobalAdmin
  flows and run E2E tests in a headless browser.
- **Decision:** A `DevImpersonation` authentication handler, registered **only** when the environment
  is Development or Testing **and** `DevImpersonation:Enabled=true`. Startup throws if it is enabled
  in any other environment. See SECURITY.md.

## ADR-013 – snake_case database naming
- **Date:** 2026-11-24 · **Status:** Accepted
- **Decision:** Use `EFCore.NamingConventions` (`UseSnakeCaseNaming`) – idiomatic PostgreSQL, friendlier
  for Power BI / SQL users.

## ADR-014 – Migrations applied by bundle in production
- **Date:** 2026-11-24 · **Status:** Accepted
- **Decision:** Development auto-migrates at startup; Production uses an EF migration bundle executed
  by the deployment process with a DDL-capable account, while the app runs with a DML-only account.

## ADR-015 – Test deployments on a shared lab IIS + PostgreSQL host
- **Date:** 2026-11-24 · **Status:** Accepted
- **Context:** A domain-joined Windows Server lab with IIS, .NET 10 Hosting Bundle and PostgreSQL 17 exists,
  but it already hosts another application with its own IIS site and database.
- **Decision:** Deploy OfficeBooking there from T08b for real Windows Authentication/AD testing, fully
  isolated: own IIS site bound by host name with SNI (does not replace the existing IP-based certificate
  binding), own app pool and folders, own database and login role on the shared PostgreSQL cluster
  (additive `pg_hba` entry only), own prefixed AD test accounts/groups. Lab names, addresses and
  credentials are kept in git-ignored `.local/LAB.md`.
- **Consequences:** Realistic IIS/Kerberos testing early; deployment scripts must be parameterized and
  must never modify resources they did not create.

## ADR-016 – Build conventions: classic .sln, central packages, analyzers as errors, xUnit v2
- **Date:** 2026-11-24 · **Status:** Accepted
- **Decision:** Classic `OfficeBooking.sln` (not `.slnx`) for broad tooling compatibility; SDK pinned via
  `global.json` (10.0.x, `latestFeature`); `Directory.Build.props` enables nullable, .NET analyzers
  (`AnalysisLevel=latest`, `AnalysisMode=Default`), `EnforceCodeStyleInBuild` and `TreatWarningsAsErrors`;
  `GenerateDocumentationFile` is on (required for IDE0005 at build) with CS1591 suppressed. Test framework
  is xUnit v2 (2.9.x) – the template default and supported by Testcontainers; v3 migration can be a later task.
- **Consequences:** Any warning fails the build; package versions change in one place only.

## ADR-017 – Dev database port, connection string handling and health output
- **Date:** 2026-11-24 · **Status:** Accepted
- **Decision:** The dev PostgreSQL container binds to `127.0.0.1:5442` (5432 is often taken by other local
  projects; configurable in `.local/dev.env`). `scripts/dev-db.ps1 up` generates the password and writes the
  connection string to user-secrets (host `127.0.0.1`, not `localhost`, to avoid a 2 s IPv6 fallback delay).
  The app fails fast at startup if `ConnectionStrings:OfficeBooking` is missing. `/health` returns per-check
  status as JSON but never exception text or connection details. Integration tests run in the `Testing`
  environment (no user-secrets) against a Testcontainers `postgres:17-alpine`.

## ADR-018 – Domain model conventions (T03)
- **Date:** 2026-11-24 · **Status:** Accepted
- **Decision:**
  - Ids: `Guid.CreateVersion7()` for entities; append-only high-volume tables (`audit_entries`, `system_logs`)
    use DB-generated `bigint` ids. `AppSetting` is keyed by its string key.
  - Time: `DateTimeOffset` with offset 0 for instants; `DateOnly`/`TimeOnly` for site-local dates/times in
    policies and booking requests; `TimeSpan` for durations/cutoffs.
  - Booking policy: one global default row (`site_id NULL`) plus optional **full** per-site override rows (no
    per-field inheritance); effective policy = site override ?? global. Half days split at a configurable
    `HalfDaySplit` time. Custom times must lie within workday hours. Max days ahead / weekends are evaluated on the
    **site-local** date. Durations are elapsed time (DST aware). Local times in a DST gap are rejected;
    ambiguous (fall-back) times are interpreted as standard time. `MaxDuration` applies to all modes.
  - Booking invariants: start < end, cannot create/reschedule a booking that has already ended (booking the rest of
    a started day is allowed), only active, not-ended bookings can be cancelled/rescheduled; reschedule may change desk.
  - `Desk.SiteId` is denormalized (set at creation) so desk codes can be unique per site via an index.
  - `User` is not `IAudited` (directory refreshes/last-seen would flood the audit log); role assignments are.
- **Consequences:** EF configurations (T04) map private setters/backing fields, store enums as text where used
  in SQL (`bookings.status`), and use the entity length constants.

## ADR-019 – PostgreSQL now, prepared for SQL Server Standard later
- **Date:** 2026-11-25 · **Status:** Accepted (product owner)
- **Context:** The first goal is a PoC for one office (PostgreSQL, lab already has it). If the service spreads
  internally it will likely be handed over to a team that standardizes on **SQL Server Standard**. Supporting
  both providers fully now would roughly double DB-related work; ignoring it would make a later port expensive.
- **Decision:** PostgreSQL is the **only implemented and tested** provider. No SQL Server code is written until it
  is requested (untested code rots). The code is structured so SQL Server can be added as a second provider:
  1. `Database:Provider` setting (default `PostgreSql`); any other value fails fast at startup with a clear message.
  2. Migrations live in their own assembly `OfficeBooking.Migrations.PostgreSql` (`MigrationsAssembly`), so a
     `OfficeBooking.Migrations.SqlServer` can be added next to it without moving history.
  3. Entity configurations are provider-neutral (keys, lengths, indexes, FKs). Everything provider-specific is
     applied in one place, `Infrastructure/Persistence/PostgreSql/`: snake_case naming, `jsonb` column types,
     `xmin` concurrency token (shadow property – no token property on domain entities), `btree_gist` +
     exclusion constraints.
  4. DB errors are translated in Infrastructure (e.g. SQLSTATE `23P01` → `BookingConflictException`, `23505` →
     unique-violation exception); Application never inspects provider error codes. The application overlap
     pre-check stays provider-neutral. A future SQL Server provider guarantees overlap with `sp_getapplock`
     (per desk and per user) + re-check inside the booking transaction, since it has no exclusion constraints.
  5. No raw SQL, `EF.Functions.*` or JSON operators outside `Infrastructure/Persistence/<Provider>/`. JSON columns
     are opaque to queries – filter/sort only on ordinary columns.
  6. Strings compared case-insensitively (usernames, desk codes, setting keys) get a normalized column used for
     lookups/unique indexes, so behaviour does not depend on collation (PostgreSQL is case-sensitive, SQL Server
     usually not).
  7. The log sink (T08) separates batching/column mapping (shared) from a small provider-specific writer.
  8. `DateTimeOffset` (offset 0) maps to `timestamptz` / `datetimeoffset`; GUID v7 ids are kept (index locality
     is weaker on SQL Server – acceptable, revisit when the provider is added).
- **Consequences:** A few hours extra in T04/T08/T14 and a code-review rule; estimated 2–4 days to add SQL Server
  later (provider config, migrations, overlap guard, log writer, Testcontainers lane with SQL Server Developer
  edition – free for dev/test). Until then SQL Server support must not be claimed. Real Windows-auth testing
  against SQL Server needs a Developer instance in the lab or the organization's test environment.

## ADR-020 – Persistence conventions (T04)
- **Date:** 2026-11-25 · **Status:** Accepted
- **Decision:**
  - EF Core 10.0.x + Npgsql 10.0.x (EF 11 needs .NET 11). `dotnet-ef` pinned in the local tool manifest.
  - Provider-specific mapping is applied by a replaced `IModelCustomizer` (`PostgreSqlModelCustomizer`) registered with
    the provider, so `AppDbContext.OnModelCreating` only applies provider-neutral configurations.
  - DB errors are translated by overriding `SaveChanges(Async)` in `AppDbContext` with a provider-registered
    `IDbExceptionTranslator`. `BookingConflictException` lives in the Domain (also thrown by the T14 pre-check);
    `UniqueConstraintViolationException` lives in Application. Concurrency conflicts stay `DbUpdateConcurrencyException`.
  - Enums are stored as text (except the `[Flags]` booking modes → integer). Booking/role-scope rules that SQL can check
    cheaply are also check constraints. FKs never cascade; audit/log/outbox tables have no FKs.
  - Unique "one global row" rules (global default policy, GlobalAdmin assignment) use NULLS NOT DISTINCT indexes.
  - Startup DB work is opt-in per setting: `Database:MigrateAtStartup` and `Database:SeedDevData` (both off by default,
    on in `appsettings.Development.json`, set by the integration-test fixture). Dev seeding outside Development/Testing
    aborts startup because it creates fictional admins.
  - `CreatedBy`/`ModifiedBy` come from `ICurrentActor` (Application); the Infrastructure default is `system` until T06
    registers the signed-in user.
  - Migration files are generated code for the analyzers (`.editorconfig` `generated_code = true`); raw SQL inside them is
    reviewed by hand. A test fails if the model has changes without a migration.
- **Consequences:** The same patterns (customizer, translator, migrations assembly) are the extension points for a SQL
  Server provider. Production needs its reference data (global default policy, default settings) created on first run –
  tracked as a follow-up in TODO.

## ADR-021 – Web shell & UI conventions (T05)
- **Date:** 2026-11-25 · **Status:** Accepted
- **Decision:**
  - Bootstrap upgraded to **5.3.9** (latest 5.3 patch) and Bootstrap Icons **1.13.2** (icon font) vendored; only the
    minified bundle + map + licence are kept. jQuery stays (3.7.1) but only for unobtrusive validation on form pages.
  - Theme = plain CSS variables (`--ob-*`) over compiled Bootstrap – no Sass build step. Desk status colours are defined
    centrally now for the booking/occupancy/floor-plan views.
  - One-off feedback after Post/Redirect/Get uses `TempData.AddStatusMessage` (JSON in the TempData cookie, rendered
    HTML-encoded as toasts). Errors and warnings stay until dismissed; success/info auto-hide after 6 s.
  - Friendly pages: `/Error` (exceptions) and `/status/{code}` (status codes without body). The correlation id shown is
    `HttpContext.TraceIdentifier`, the same value the logs are enriched with (T08).
  - UI text is **English** for now (open question on localization remains); navigation targets of later tasks exist as
    placeholder pages so links never 404. The Admin dropdown is a disabled placeholder until roles exist (T07).
  - `/Dev/StyleGuide` documents the components and is served in Development/Testing only (404 elsewhere).
  - Visual review tooling: `scripts/screenshot.ps1` → Node + `playwright-core` (pinned, `scripts/screenshot/`) driving the
    installed Microsoft Edge (no browser download). Fails on console errors / failed sub-resource requests.
- **Consequences:** Node.js is a dev-only prerequisite for screenshots. The style guide uses inline `style` attributes
  (swatches) – acceptable because it never runs in Production; revisit when the CSP is introduced (T22).

## ADR-022 – Windows authentication, user provisioning and dev impersonation (T06)
- **Date:** 2026-11-25 · **Status:** Accepted
- **Decision:**
  - Default authentication scheme is a policy scheme that forwards to **Negotiate** (`Microsoft.AspNetCore.Authentication.Negotiate`;
    on Kestrel it does Kerberos/NTLM itself, in IIS it forwards to the server's Windows Authentication) or, when registered
    and a user is requested (header `X-Dev-Impersonate` > cookie `ob.dev-impersonate` > `DevImpersonation:DefaultUser`),
    to **DevImpersonation**. Impersonation only accepts users that exist in the database and issues a Windows-like
    principal (name + primary SID), so the same provisioning/role code runs for real and impersonated users.
  - Provisioning lives in `IClaimsTransformation` → Application `UserProvisioningService` (in its own DI scope): match by
    SID; create on first sign-in from directory data, else from the principal name; refresh directory data at most every
    `Identity:DirectoryRefreshInterval` (1 h); the sign-in name always follows the principal (renames). Result cached per
    server for `Identity:UserCacheDuration` (10 min) under a striped per-SID lock; races between servers are retried
    (unique SID / row version). Cache key helper `UserProvisioningClaimsTransformation.CacheKey(sid)` for later invalidation.
  - Fallback authorization policy = authenticated **and** has `ob:user_id` – deactivated users are denied (403) without
    a separate check. Anonymous endpoints skip failures from the database so `/health` and error pages work during outages.
  - `IDirectoryService` port (Application) with `ActiveDirectoryDirectoryService` (AccountManagement, Windows only, graceful
    fallback + 5-minute back-off when not domain-joined / no DC) and `FakeDirectoryService` (`Directory:Provider=Fake`,
    Development/Testing only). Group names are available (`GetGroupNamesAsync`) but not used until T07.
  - Development: impersonation enabled with no default user (real Windows sign-in until a user is picked in
    `/Dev/Impersonate`). Testing (integration tests): default user `DOMAIN\test.user1`, fake directory.
  - Status code pages are skipped for NTLM/Kerberos handshake responses (`401` + `WWW-Authenticate: Negotiate <token>`),
    because re-executing the pipeline mid-handshake fails.
- **Consequences:** No login page and no cookies for real users. The AD lookup uses the app pool identity (gMSA needs read
  access to user objects). Role checks (T07) can read groups from the Windows token or `IDirectoryService`.

## ADR-023 – Temporary demo login for the external PoC test
- **Date:** 2026-11-25 · **Status:** Accepted (product owner) – implemented in T17c; **amended by ADR-044** (quick
  tunnel without Cloudflare Access, as no Cloudflare account/domain is available)
- **Context:** Colleagues will test the PoC from their own (company, domain-joined) machines through a temporary
  Cloudflare tunnel to the lab. Windows Authentication does not work there (no reachable domain controller, NTLM does
  not survive the proxy), and the app becomes reachable from the internet.
- **Decision:**
  - A temporary forms login `/templogin` in parallel with Windows Authentication, **off by default**
    (`DemoLogin:Enabled`) with an end date (`DemoLogin:ExpiresAt`) and bound to the demo host name only.
  - **Local demo accounts** (password hashes in server configuration, mapped to fictional SIDs) – passwords are **not**
    validated against AD, so the internet-facing form cannot be used to guess or lock out domain passwords.
  - **Cloudflare Access** (e-mail one-time PIN for invited addresses) in front of the tunnel is the main protection;
    the app adds rate limiting, antiforgery, secure cookies, a visible banner and login logging.
  - The PoC test runs on an agreed, tagged commit (`poc-test-N`), may be repeated after fixes, and starts only when floor
    plan mapping and desk booking work (backend first). Afterwards the feature is disabled and the external pieces
    removed; the code is kept (disabled) in case it is needed again.
- **Consequences:** Deviates from the "no username/password form" requirement for the PoC only (noted in REQUIREMENTS).
  Must never be enabled on the production intranet installation; revisit/remove before v1.0 if unused.

## ADR-024 – Role resolution and admin scope (T07)
- **Date:** 2026-11-25 · **Status:** Accepted
- **Decision:**
  - Roles are resolved in the claims transformation right after provisioning (`IUserAccessResolver`, Application) and
    cached together with the user per server (same key and duration as ADR-022). Sources: DB assignments
    (GlobalAdmin / SiteAdmin per site), membership in `Authorization:GlobalAdminGroups` read through `IDirectoryService`
    (nested groups; only queried when groups are configured; case-insensitive, a `DOMAIN\` prefix is ignored) and
    `Authorization:BootstrapGlobalAdmins`.
  - The bootstrap list is effective **only while no active user holds a GlobalAdmin assignment** in the database (fresh
    installation); AD-group admins do not count, because the app cannot enumerate group members. Each grant logs a Warning.
  - Claims: `ob:role` (custom type, not `ClaimTypes.Role`) and `ob:admin_site` per site. Policies `RequireGlobalAdmin`,
    `RequireAnyAdmin` (folder convention on `/Admin`), resource-based `SiteAdminRequirement` + `SiteResource(siteId)`.
  - `IAccessScope` (Application port, Web implementation from claims) + `WhereAdministrable` filter every admin query;
    Site Admins of a deactivated site keep their scope (they may need to reactivate it).
  - Group lookup uses `IDirectoryService` rather than the Windows token, so impersonated users (no token) and real users
    follow the same path; the extra LDAP call happens at most once per cache period.
- **Consequences:** Role changes apply after the cache period unless the user's cache entry is removed (T13 does this on
  role change / deactivation). Each server keeps its own cache (up to 10 min delay on the others).

## ADR-025 – Global Admin groups: server configuration as root of trust + GUI management
- **Date:** 2026-11-25 · **Status:** Accepted (product owner)
- **Context:** Editing a file to name the Global Admin AD group is not user friendly; on the other hand the product
  owner is concerned that someone could edit that file to gain admin rights.
- **Decision:**
  - Server configuration (`Authorization:GlobalAdminGroups`, `BootstrapGlobalAdmins`) stays as the **root of trust and
    recovery path**: it works on a fresh installation (no admin exists yet to use the GUI) and when a wrong group was
    entered in the GUI. The install script asks for the values, so nobody edits the file by hand (T08b/T24).
  - In addition Global Admins manage further Global Admin AD groups in the GUI (T13): stored in the database, audited,
    config groups shown read-only, removing the last path to Global Admin is refused.
  - File tampering: whoever can write the server's configuration already controls the server (app binaries, connection
    string), so the file adds no new attack path. Mitigations: NTFS ACLs (administrators write, app pool identity read
    only), startup log of the config-sourced admin groups/bootstrap entries (T08), deployment on the internal network only.
  - **Site-level admins are managed in the GUI only** (product owner 2026-11-25): per site, one or more users and/or
    AD groups can be made Site Admin (DB, audited, scoped by `IAccessScope`); nothing site-specific in configuration.
    This extends ADR-007 (per-site AD groups are optional, not required). Global Admin stays independent of site admins.
- **Consequences:** Two sources of Global Admin groups (config + DB); the resolver merges them. The resolver also maps
  per-site AD groups to Site Admin; directory groups are fetched only when at least one group mapping exists (config or
  DB), once per cache period.

## ADR-026 – Logging pipeline and error handling (T08)
- **Date:** 2026-11-25 · **Status:** Accepted
- **Decision:**
  - Serilog 4 + `Serilog.AspNetCore` **10.0.0** (v11 pulls in Microsoft.Extensions 11 packages on net10.0). Registered
    with `AddSerilog(..., preserveStaticLogger: true)`: no global `Log.Logger`, so several hosts in one process (integration
    tests) do not share or dispose each other's logger; the request logging middleware gets the host's logger explicitly.
  - Levels, console and file come from the `Serilog` section (`ReadFrom.Configuration` with the Console/File sink
    assemblies named explicitly – dependency-context scanning differs under the test host). `WriteTo` uses named
    sections (`WriteTo:File:Args:path`) so single settings can be overridden by environment variables.
  - The database sink (ADR-009) is configured in code from `SystemLogs:*`: Serilog's built-in batching (queue limit,
    retry with back-off, `SelfLog` on failure – never fails a request), provider-neutral mapper, provider-specific writer
    (PostgreSQL binary `COPY`, own data source without logger → no feedback loop) – ADR-019 §7.
  - Column properties: `CorrelationId` (= `TraceIdentifier`), `Username`, `RequestPath` from the current `HttpContext`
    at emit time (works for the outermost exception handler too); `Module`/`Action`/`SiteId` from a logging scope
    (`logger.BeginOperation`). Stored level names follow the requirements (Critical, not Fatal); messages are rendered
    like the file (`{Message:lj}` – strings without quotes).
  - Request summaries: one event per request; Information normally, Debug for `/health` and static files, **Warning** for
    5xx (the exception itself is logged once at Error by `UnhandledExceptionHandler`; the middleware's own diagnostics are
    suppressed). Only Warning+ summaries go to the database (`SystemLogs:RequestLogMinimumLevel`) to keep the table for
    troubleshooting, not traffic statistics.
  - Unhandled exceptions outside Development: `IExceptionHandler` logs Error (module `Web`, action = endpoint, original
    path) and returns ProblemDetails with `correlationId` for `/api/*` or JSON-only clients; HTML clients are re-executed
    to `/Error`. Development keeps the developer exception page.
  - EF Core's `CommandError`, `SaveChangesFailed` and `QueryIterationFailed` events are downgraded to Debug: EF logs them
    before the caller can handle the exception, which produced Error noise for expected cases (booking overlap,
    provisioning races, migrations-history probe on an empty database – T04 follow-up). Rule: whoever catches an
    exception logs it; unhandled ones reach the global handler. 2026-12-03: `ConnectionError` and `TransactionError` too (a background
    job's connection cancelled during host shutdown logged Error – flaky CI test `MigratingAnEmptyDatabase_LogsNoErrors`).
  - `/Dev/Throw` (Development/Testing, signed-in users) forces an exception for verification.
- **Consequences:** File log path is relative to the working directory by default – production sets an absolute path
  and gives the app pool write access (T08b/T24). Events logged before the schema exists (migrate at startup on an empty
  database) reach `system_logs` only after a retry. Background jobs must log their own exceptions.

## ADR-027 – Audit entry content and site resolution (T09)
- **Date:** 2026-11-25 · **Status:** Accepted
- **Context:** ADR-010 decides *where* audit is captured; the viewer (T19) and site scoping need a fixed format.
- **Decision:**
  - One `audit_entries` row per changed `IAudited` entity per SaveChanges, added to the same context before EF saves
    (same transaction). A failed or cancelled save detaches the unsaved audit rows, so a retry does not duplicate them.
  - Values: JSON object, CLR property names, enums as text. Created → all values in `new_values`; Deleted → all values in
    `old_values`; updates → only properties whose value really changed (both columns). An update with no real change
    writes nothing. Not recorded: the key (`entity_id`), shadow properties (row version), `Created*/Modified*` stamps.
  - Actions: `Created`, `Modified`, `Deleted`; `Deactivated`/`Reactivated` when `IsActive` changes; `BookingCancelled`
    when a booking's status becomes Cancelled; `BookingRescheduled` when desk/start/end change. Named in `AuditActions`.
  - Who/when: `ICurrentActor` (user id + `DOMAIN
ame`, `system` outside requests), one `IClock` reading per save,
    correlation id from the new Application port `ICorrelationContext` (Web: `HttpContext.TraceIdentifier`, same value as
    `system_logs.correlation_id`; default: none).
  - Site: own id for sites, `site_id` for buildings/desks/role assignments/policies, walked for floors (building) and
    areas (floor → building) and bookings (desk). Tracked entities are used first (also those added in the same save),
    missing parents are fetched with one no-tracking query per level. App settings and the global default policy: `null`.
- **Consequences:** Saves of floors/areas/bookings whose parents are not tracked cost one extra small query per level.
  New audited entity types with a site must be added to `AuditSiteResolver`. Dev seeding produces audit rows (user `system`).

## ADR-028 - Server installation: settings file outside the app folder, install script, IIS authentication (T08b)
- **Date:** 2026-11-25 · **Status:** Accepted
- **Context:** The first IIS deployment (lab, ADR-015) needs a repeatable install that writes the root-of-trust settings
  (ADR-025) without hand-editing, survives redeployments and keeps the DDL/DML account split (ADR-014).
- **Decision:**
  - **Server settings file** `<InstallRoot>\config\appsettings.Server.json`, named by the app pool environment variable
    `OFFICEBOOKING_SETTINGS_FILE` (`ServerSettings.AddServerSettingsFile`). It is a required JSON source placed after
    `appsettings.{Environment}.json` and before the unprefixed environment variables, so environment variables and the
    command line still override single values. Holds the app connection string, `Authorization:*`, `Directory:*` and the
    absolute file-log path. Outside the app folder, so the binaries can be mirrored on every deploy.
  - **`deploy/New-OfficeBookingPackage.ps1`** builds `artifacts/package(.zip)`: framework-dependent win-x64 publish
    (without `appsettings.Development.json`), EF migration bundle `efbundle.exe`, the installer and `version.txt`.
    Release builds map source paths (`PathMap`) so stack traces on servers carry no build-machine paths.
  - **`deploy/Install-OfficeBooking.ps1`** (Windows PowerShell 5.1, administrator, idempotent): certificate (PFX import
    or thumbprint, SAN must match), folders `app` / `config` / `data\logs`, app pool (No Managed Code,
    ApplicationPoolIdentity, env variable), settings file (asks for Global Admin AD group(s) and optional bootstrap
    admins when not given and not configured; keeps existing values otherwise), NTFS ACLs (inheritance removed;
    administrators + SYSTEM full; app pool read on `app` and `config`, modify on `data\logs`), app pool stop + robocopy
    mirror, migrations with the DDL account (password used once, never stored; the bundle builds the app host, so the
    connection string is also passed as environment variable to that process), site + `https` host-name binding with
    **SNI** and its own `hostname:port` certificate binding (never touches IP-based bindings or other sites), start and
    `/health` check. It refuses to change a same-named site with another path or a binding owned by another site.
  - **IIS authentication:** Windows **and** anonymous authentication are enabled for the site. Anonymous is needed for
    `/health` and the static assets of the friendly 401/403 pages; every other endpoint is protected by the app's
    fallback policy, whose challenge makes IIS send `WWW-Authenticate: Negotiate, NTLM` (the Negotiate handler forwards
    to IIS). Kerberos works with an `HTTP/<host>` SPN on the server's computer account (ApplicationPoolIdentity).
  - **Database accounts:** owner/migration role (DDL) and a DML-only app role with default privileges granted by the
    owner on tables, sequences and functions in `public`; `PUBLIC` has no access to the database or schema.
- **Consequences:** Changing a setting means re-running the installer (or editing the ACL-protected file as an
  administrator). Data Protection keys are not persisted explicitly yet (app pool profile) - T22/T24. The production
  guide (T24, `docs/DEPLOYMENT.md`) reuses both scripts.

---

## ADR-029 – Location admin conventions (T10)
- **Date:** 2026-11-25 · **Status:** Accepted
- **Decision:**
  - Admin services return `AdminResult` outcomes instead of throwing for expected failures; page models map
    NotFound → 404, Forbidden → 403 (out of scope / wrong role), Invalid → field errors, Conflict → form message.
    Scope is checked in the service with the site id **read from the database** (route ids only identify the row);
    "create site" additionally has the `RequireGlobalAdmin` page policy.
  - Only Global Admins create sites. Site Admins edit, deactivate and reactivate their own sites (incl. code and time
    zone) and manage buildings on them. Nothing is hard-deleted in T10 (deactivate only, ADR-011).
  - Unique: site code (existing), site name, building name per site – unique indexes plus a case-insensitive
    `LOWER()` pre-check in the service; a race is caught as `UniqueConstraintViolationException` and shown as a field error.
  - Optimistic concurrency on edit forms: the provider row version (`xmin`) is round-tripped as an opaque string
    (`RowVersions`, also handles SQL Server `byte[]`); a stale save shows "changed by someone else" and keeps the newer data.
  - Time zone picker: IANA ids from the OS database; on Windows, Windows ids are mapped to IANA ids per ICU region so
    city zones (e.g. `Europe/Stockholm`) are offered; labels show the current UTC offset. New sites default to the
    server's zone. Destructive actions confirm via `data-confirm` on the form (handled in `site.js`, no inline JS).
- **Consequences:** Deactivating a site/building does not touch existing bookings; T14/T15 must treat an inactive
  ancestor as not bookable. Changing a site's time zone changes how stored (UTC) bookings are displayed – the edit
  page warns about it.

## ADR-030 – Floors, areas, desks admin; hard delete of unreferenced locations (T11)
- **Date:** 2026-11-25 · **Status:** Accepted
- **Decision:**
  - Same conventions as ADR-029 (AdminResult, scope check on the site read from the DB, row versions, case-insensitive
    unique names: floor per building, area per floor, desk code per site incl. inactive desks).
  - Navigation is hierarchical: site → building → floor → area (each a details page listing its children) with
    breadcrumbs; a notice shows when an ancestor is inactive (nothing below it is bookable).
  - **Hard delete** (ADR-011) is offered for buildings, floors, areas and desks only while nothing references them:
    building/floor/area without any children (active or not), desk never booked (any status – bookings are never
    deleted). Otherwise the action is refused and the admin deactivates instead. The pre-check is backed by the FK
    `RESTRICT` constraints; a concurrent insert surfaces as `ReferenceConstraintViolationException` (provider-neutral
    translation) and is shown as "in use". Deletes are audited (`Deleted`). Sites are still only deactivated
    (policies, role assignments and audit rows reference them).
  - Desks: bulk-add by range (`A01-A20`, max 100, all or nothing when any code is taken); "bookable" toggle blocks new
    bookings without deactivating; a desk may move to another area of the **same** site only (its `site_id` is fixed).
    Resource type and capacity are not editable yet (desks only in v1).
- **Consequences:** Deleting children first is required before deleting a parent (no cascading delete).
  T14/T15 must honour `is_bookable` and inactive ancestors.

---

## ADR-031 – Booking policy administration (T12)
- **Date:** 2026-11-25 · **Status:** Accepted
- **Decision:**
  - Roles: only **Global Admins** edit the global default policy (page policy `RequireGlobalAdmin` + service check). Site
    Admins create, edit and remove the **full** override (ADR-018) of their own sites; the site id is read from the
    database. Site Admins see the global default read-only on the overview. (May change with the "power user" question.)
  - Effective policy = site override ?? saved global default ?? built-in `BookingPolicySettings.Default`
    (`IBookingPolicyResolver`, `PolicySource`). The built-in fallback covers installations without a global row
    (non-dev environments have no seed); the global editor then shows "not saved yet" and saving creates the row.
  - Removing an override **deletes** the row (audited `Deleted`) – policies are not referenced by bookings, so there is
    nothing to deactivate. A new override starts from the global default's values.
  - Form units: times as `HH:mm` (seconds dropped); max duration and cancellation cutoff as whole **minutes** (empty = no
    limit); future settings (check-in, auto-release) are not on the form and keep their stored values (a new override
    copies them from the policy the site used before).
  - Concurrency: the override/global row version is round-tripped; a form rendered without a row while one exists now
    (or the reverse), a stale version, or a unique-index race on `site_id` is a conflict ("changed by someone else").
  - Preview: for the **saved** effective policy, the page shows today (site date), last bookable date and every allowed
    slot of the next bookable date in local time and UTC, computed with `BookingPolicy.Evaluate`, so it also flags slots
    the policy itself rejects (e.g. a 9 h full day with a 4 h max duration).
  - Policy changes apply to new bookings/cancellations only; existing bookings are not re-validated.
- **Consequences:** T14 must resolve policies via `IBookingPolicyResolver`. T24 still creates the global row on first run
  (so it is audited and visible), but the app is safe without it.

## ADR-032 – Users & roles administration, Site Manager role, AD group mappings (T13)
- **Date:** 2026-11-26 · **Status:** Accepted (product owner: Site Manager role; Site Admins appoint admins of their sites)
- **Decision:**
  - New per-site role **Site Manager**: manages the site's buildings, floors, areas and desks and (from T14/T16) other
    people's bookings; may view the site but not edit/deactivate it, not its booking policy and not who administers it.
    Claims `ob:role=SiteManager` + `ob:managed_site`; `IAccessScope.ManagedSiteIds`, `CanManageSite`/`WhereManageable`
    for location management, `CanAdministerSite`/`WhereAdministrable` for everything else. Policy
    `RequireSiteOrGlobalAdmin` keeps Site Managers out of `/Admin/Users`, `/Admin/Policies` and the site access page.
  - **Site Admins appoint** Site Admins and Site Managers of their own sites (users and AD groups); Global Admins for all
    sites. A user or group has one role per site – granting the other role replaces it (audited delete + create).
  - AD groups managed in the GUI live in `role_group_mappings` (audited, hard-deleted on removal – nothing references
    them): Global Admin groups (Global Admin only; config groups shown read-only, a config group cannot be added again)
    and per-site Site Admin/Site Manager groups. The group must exist in AD when the directory answers; when it cannot
    be reached the mapping is saved with a warning. Names are matched upper-case without `DOMAIN\` prefix. The resolver
    fetches the user's groups once per cache period when any group mapping (config or DB) exists.
  - **Last Global Admin path** (ADR-025): revoking a Global Admin assignment, deactivating its user or removing a GUI
    Global Admin group is refused when afterwards there is no config group, no other GUI group and no other active
    assigned user (bootstrap entries do not count). Best-effort check (two simultaneous removals are not serialized).
  - Users: only users who signed in once exist (adding a person by `DOMAIN\name` requires that; groups cover the rest).
    Global Admins deactivate/reactivate users (not themselves); assignments are kept but have no effect. User rows are
    `IPartiallyAudited`: only `IsActive`/`DeactivatedAt` changes are audited (no audit on provisioning/last seen).
    "Refresh from directory" re-reads display name, e-mail and office (Site Admins and Global Admins).
  - Cache: `IUserAccessCache` – a role change removes the user's cache entry; a group mapping change bumps a generation
    number so every cached user reloads. Other servers apply changes after `Identity:UserCacheDuration` (10 min).
  - Site Admins see roles only on their sites; other roles of a user are shown as a count.
- **Consequences:** T14/T16 must let Site Managers manage bookings on their sites (`CanManageSite`). T19 (audit viewer)
  should scope `RoleGroupMapping`/`UserRoleAssignment` entries by `site_id` (already set). Adding people before their
  first sign-in would need a directory lookup by name (not built).

## ADR-033 – Booking application service (T14)
- **Date:** 2026-11-26 · **Status:** Accepted
- **Decision:**
  - `IBookingService` (Application/Bookings) has three commands: create, cancel, reschedule. Results are a
    `BookingResult` (`Success`/`NotFound`/`Forbidden`/`Unavailable`/`PolicyViolation`/`Conflict`/`Concurrency`/
    `InvalidState`) with a user-facing English message – expected failures are never exceptions for the caller.
  - **Ownership:** users create bookings for themselves and change only their own. Site Managers, Site Admins (of the
    desk's site) and Global Admins (`CanManageSite`) may book for another active user and cancel/reschedule any booking on
    their sites; moving someone else's booking to another site requires managing that site too. The site id comes from the
    desk row in the database. Not allowed → `Forbidden` (logged as Warning).
  - **Policy:** the effective policy of the desk's site (`IBookingPolicyResolver`) applies to every new slot, also for
    managers. `MaxActiveBookingsPerUser` counts the user's upcoming active bookings **on that site** (excluding the one
    being moved). The cancellation cutoff applies to owners on cancel **and** reschedule (moving gives up the slot like a
    cancellation); managers are not bound by it, including for their own bookings. The count is best effort (two
    simultaneous requests may both pass the limit).
  - **Bookable desk:** desk active and bookable, and its area, floor, building and site active.
  - **Overlap:** pre-check (desk first, then user; the booking being moved is excluded) for a friendly message; the
    exclusion constraints are the guarantee. A race lost at the database: `23P01` → `BookingConflictException` →
    `Conflict`. Two conflicting inserts at the same instant can make PostgreSQL abort one with a **deadlock (40P01)**;
    Infrastructure translates deadlock/serialization failure to `TransientDatabaseException` (also when EF's execution
    strategy wraps it in `InvalidOperationException`) and the booking service retries the save (3 attempts), which then
    reports the ordinary conflict.
  - **Concurrency:** cancel/reschedule accept the row version the user saw (optional); stale → `Concurrency`.
  - **Outbox:** `BookingCreated`, `BookingCancelled`, `BookingRescheduled` in `integration_outbox_messages`, same
    SaveChanges as the booking. Payload (camelCase JSON, `version: 1`): bookingId, deskId, siteId, userId, startUtc,
    endUtc, status, actorUserId – add fields, never rename. No dispatcher yet.
  - **Logging:** module `Booking`, actions `CreateBooking`/`CancelBooking`/`RescheduleBooking`, site id in scope; success
    Information, rule failures Warning (conflicts say whether the pre-check or the database detected them).
- **Consequences:** T15/T16 call the service and map outcomes to UI messages; `BookingSummary` already carries site-local
  times. A future SQL Server provider must also map its deadlock error (1205) to `TransientDatabaseException`.

## ADR-034 – Booking UI: find & book a desk (T15)
- **Date:** 2026-11-26 · **Status:** Accepted
- **Decision:**
  - The home page (`/`) is the booking page. The filter is a plain GET form (site → building → floor, date, slot,
    custom times) so every view is a shareable URL and works without JavaScript; `booking.js` submits on change and
    leaves out lower levels when a higher one changes (the server then picks the remembered or first floor).
  - Only active sites/buildings/floors with at least one active desk (resource type Desk) in an active area are offered.
    Inactive areas/desks are not shown; active desks with `IsBookable = false` show as "Not bookable".
  - **Defaults from the site's effective policy:** first allowed slot (full day → morning → afternoon → custom), first
    bookable day (today, unless the workday is over or it is a blocked weekend day), custom times = workday capped at
    `MaxDuration`. The date field is limited to today…today+`MaxDaysAhead`; a date outside the range is kept and the
    policy violations are shown above the grid (desks stay visible, booking is disabled).
  - **Remember last choice:** the last floor shown is kept in a functional cookie `ob.lastFloor` (HttpOnly, SameSite=Lax,
    1 year, validated against the location tree) – no schema change. Date and slot are not remembered (changed by
    ADR-074: remembered until the end of the day).
  - **Privacy:** originally the grid showed only *whether* a desk is taken – superseded by ADR-036 (per-site setting,
    names shown by default).
  - **Booking:** a free desk opens a confirmation dialog (desk, place, time in site local time + zone); the POST calls
    `IBookingService.CreateAsync` for the signed-in user only (booking for others stays in the service, UI later).
    Result → PRG redirect to the same grid with a toast: success = green, conflict (e.g. "Desk already booked for the
    selected time.") = warning, other failures = danger with the service's message. Form values (floor) are only used
    for the redirect; authorization uses the desk's site from the database.
  - Status is never colour-only (text "Free/Booked/Yours/Not bookable"); colours come from the `--ob-desk-*` tokens.
  - **Write lock (amends ADR-033):** found while testing – with several simultaneous requests for the same desk the
    exclusion-constraint inserts deadlock in chains (each cycle detected only after `deadlock_timeout`), retries re-form
    the cycles and requests could fail after ~40 s. Create and reschedule now run in a transaction that first takes
    `pg_advisory_xact_lock` keys for the desk and the booking's user (sorted; `IBookingWriteLock`, provider-specific in
    `Persistence/PostgreSql/`). Contenders queue, the next one sees the committed booking and gets the normal conflict;
    `MaxActiveBookingsPerUser` becomes exact per user. The exclusion constraints remain the guarantee.
- **Consequences:** a SQL Server provider needs an `IBookingWriteLock` with `sp_getapplock`. T16 reuses the result
  messages; T17/T17b reuse `IDeskAvailabilityQueries` statuses and the desk tile styles.

## ADR-035 – My bookings: list, cancel, reschedule (T16)
- **Date:** 2026-11-26 · **Status:** Accepted
- **Decision:**
  - `IMyBookingsQueries` (Application/Bookings) returns only the signed-in user's own bookings – also for admins (managing
    other users' bookings gets its own UI later). Tabs: **Upcoming** = active and not ended (soonest first, incl. ongoing
    ones shown as "In progress"); **History** = everything else (cancelled, completed, no-show, active-but-ended shown as
    "Completed"), most recent first. Pages of 20 (`?p=`; `page` is reserved by Razor Pages), out-of-range pages clamped.
  - Each item says whether it can be changed now (`CanChange`) with the same rule as `BookingService`: owners are bound by
    the site's cancellation cutoff (cancel and reschedule), managers of the site are not. A blocked item shows the policy
    message instead of the buttons; the service still enforces the rule on post.
  - **Cancel:** confirmation dialog (`my-bookings.js`; `?cancel=` inline confirmation without JavaScript) → POST with the
    row version the user saw → `IBookingService.CancelAsync` → PRG back to the same tab + toast. Cancelled bookings stay
    in the history ("cancelled by an administrator" when someone else cancelled them).
  - **Reschedule:** `/MyBookings/Reschedule/{id}` – 404 for bookings of other users. Same site only (floors of the
    booking's site); the current slot is preselected (`MyBookingsQueries.CurrentRequest`: matching named slot, else custom
    times when allowed, else the first allowed slot). The grid uses `BookingSelection.IgnoreBookingId` so the booking
    being moved neither blocks its desk, nor counts as an own overlap or towards `MaxActiveBookingsPerUser`; only an own
    booking can be ignored. The current desk is marked "current". POST → `RescheduleAsync` with the row version.
  - Shared booking UI: partials `_SlotPicker` and `_DeskGrid` (model `Ui/DeskGrid`), texts/formatting in
    `Ui/BookingDisplay` (outcome → toast: conflict = warning, other failures = danger).
- **Consequences:** moving a booking to another site means cancel + book again for now. A manager view of other users'
  bookings (T21 or own task) can reuse `MyBookingItem`-like rows with a site-scoped query.

## ADR-036 – Occupancy by date and the "who booked" privacy setting (T17)
- **Date:** 2026-11-26 · **Status:** Accepted
- **Decision:**
  - **Privacy setting** (owner answer 2026-11-26): `sites.show_booked_by` (default true, also for existing sites), edited on
    the site edit page – i.e. by Site Admins of the site and Global Admins (Site Managers cannot edit site settings,
    ADR-032). Rule (`BookedByVisibility`): names visible when the setting is on, or when the viewer can manage the site
    (Site Admin/Site Manager of the site, Global Admin). Own bookings are always shown as "Yours"/"You". Only the AD
    display name is shown, never the username or e-mail. Applies to the booking grid (amends ADR-034's "never by whom")
    and the occupancy view. Occupancy figures themselves are never secret.
  - **Occupancy view** `/Occupancy`: open to every signed-in user; filter site + floor + date (any date within ±5 years
    of today, else today; default today in the site's time zone); prev/today/next links; read only with a "Book on
    this floor" link for today and later.
  - **Counting rules:** the day is the site-local calendar day (DST days are 23/25 h; a non-existent midnight starts at
    the first valid time). A desk is *occupied* when at least one non-cancelled booking (Active, Completed, NoShow – ended
    bookings are history and count) overlaps that day; several bookings on one desk count once. *Capacity* = active
    bookable desks plus not-bookable desks that are occupied anyway. Only active desks (type Desk) in active
    areas/floors/buildings count. Percent rounds half away from zero and is capped at 100.
  - **Performance:** the site summary is two aggregate queries (desks per floor; occupied desks per floor via `EXISTS`
    on the `(desk_id, start_utc)` index); the floor view loads one floor's desks and that day's bookings. Measured on
    the dev machine with 5 000 desks on one site (500 per floor) and ~515 000 bookings: `/Occupancy` 60–95 ms,
    booking grid ~20 ms (full page incl. rendering).
- **Consequences:** the admin dashboard (T21) and Power BI views can reuse the counting rules (`Occupancy`). A per-slot
  (AM/PM) or hourly occupancy breakdown is not part of v1.

## ADR-037 – System Logs portal (T18)
- **Date:** 2026-11-26 · **Status:** Accepted
- **Decision:**
  - **Who:** Global Admins and Site Admins (folder policy `RequireSiteOrGlobalAdmin` on `/Admin/Logs` + check in
    `SystemLogQueries`). Site Managers have no access – logs contain usernames and technical details beyond location
    management (ADR-032). Global Admins see every entry; Site Admins only entries whose `site_id` is a site they
    administer. Entries **without a site** (HTTP summaries, unhandled exceptions, startup, identity) are global and
    visible to Global Admins only – a Site Admin could otherwise read other sites' errors. A detail page outside the
    scope answers 403 (decided from the stored `site_id`, never from the request); related entries of the same request
    are filtered by the same scope.
  - **Filters** (GET query, combined with AND): free text (`q`, case-insensitive substring of message, exception or
    request path), user (substring of `DOMAIN\name`), level = **minimum** level (`Warning` = Warning, Error, Critical),
    site (or "no site" for Global Admins), module (exact, case-insensitive; suggestions from a fixed list), UTC date
    range (inclusive days), correlation id (exact). Unusable values (bad dates, unknown level/site) are ignored; an end
    date before the start date shows a form error. Criteria are capped at 200 characters.
  - **Portability (ADR-019):** text filters use `ToLower()/ToUpper().Contains()` (LINQ, parameterized; `%`/`_` are not
    wildcards) instead of PostgreSQL `ILIKE`/`EF.Functions`. No index supports substring search – acceptable for the
    retention-bounded table; date and level filters use the existing `timestamp` / `(level, timestamp)` indexes.
  - **Paging:** offset paging, 50 per page, newest first (`timestamp DESC, id DESC`), page clamped to the last page;
    the list shows the first 300 characters of the message. Detail view: all columns, exception + stack trace,
    `properties` pretty-printed (empty `{}` hidden) and up to 100 entries with the same correlation id.
  - **Time:** shown and filtered in **UTC** (entries span sites and time zones; many have no site) – an exception to
    the "site time zone in the UI" rule, labelled "(UTC)" everywhere.
  - Viewing logs is not itself logged or audited (read-only); denied access is logged as a Warning (module `Admin`).
- **Consequences:** the audit viewer (T19) can link to `/Admin/Logs?cid=<correlation id>`. If the table grows beyond
  what the retention job (T20) keeps small, `COUNT(*)` for the page total is the first thing to revisit (T25).

## ADR-038 – Floor plans: mapping tool and click-to-book (T17b)
- **Date:** 2026-11-26 · **Status:** Accepted
- **Context:** Before v1.0 admins must be able to map desks on a floor plan and users book by clicking a desk. Details
  agreed with the product owner 2026-11-26: raster images (PNG/JPEG/WebP), areas as **rectangles**, **zoom + pan**,
  **one plan per floor** for now – larger offices (several buildings, floors per building, maybe several plans per
  floor) may come later, so the model should not block that.
- **Decision:**
  - **Model:** `floor_plans` (metadata, unique `floor_id`), `floor_plan_images` (bytes, 1:1), `floor_plan_desks`
    (desk position, unique `desk_id`) and `floor_plan_areas` (rectangle per area). Placements reference the *plan*,
    not the floor, so several plans per floor only need the unique index on `floor_plans.floor_id` relaxed (plus UI).
    Positions are **fractions 0–1 of the image** (4 decimals, `double`): replacing the image with another resolution
    keeps the layout.
  - **Storage:** image bytes in the database (`bytea`, own table so metadata queries never load them) – no file store
    to back up, secure or share between IIS nodes; plans are few and ≤ 10 MB. Not re-encoded (no image library).
  - **Upload validation:** max 10 MB (request limit 10.5 MB on the editor page); the type is **detected from the file
    header** (PNG IHDR, JPEG SOFn, WebP VP8/VP8L/VP8X) – the browser's content type and the extension are ignored; SVG,
    GIF and everything else are rejected (SVG can carry script). Size 50–16 384 px per side. SHA-256 is stored.
  - **Serving:** `GET /floor-plans/{planId}/image?v=<hash prefix>` (signed-in users; fallback policy). Visible while
    the floor, building and site are active, and always to those who manage the site (the editor). Sent with the
    detected content type, `X-Content-Type-Options: nosniff`, `Content-Security-Policy: default-src 'none'; sandbox`,
    an ETag, and `private, max-age=1y, immutable` when the version matches (a new image = new URL).
  - **Audit:** `FloorPlan`, `FloorPlanDesk`, `FloorPlanArea` are audited (site resolved via floor / desk / plan); the
    image bytes are not (the audited `ImageSha256` records a replacement). A layout save increments
    `FloorPlan.LayoutVersion`, so it is an audited change of the plan and is guarded by the plan's row version
    (stale editor → conflict message).
  - **Access:** same as the location hierarchy (Global Admin, Site Admin, Site Manager of the floor's site – ADR-032);
    page `/Admin/Sites/Floors/Plan/{floorId}`, linked from the floor page.
  - **Editor** (`floor-plan-editor.js`): desks mode – select a desk in the list or on the plan, click to place, drag
    to move, arrow keys nudge, Delete removes; areas mode – select an area and drag a rectangle, drag to move. The whole
    layout is posted as JSON on "Save layout" (desks/areas not listed come off the plan); the server checks every desk
    and area belongs to the floor. Without JavaScript only upload/remove work.
  - **Clean-up:** deleting a desk or area removes its placement, deleting a floor removes its plan, moving a desk to
    another floor takes it off the old plan, removing the plan removes the layout (all tracked EF changes).
  - **Viewing** (`_FloorPlan` partial + `floor-plan.js`): shown above the desk grid on the booking page, the reschedule
    page and the occupancy view when the floor has a plan. Markers use the grid's statuses/colours and its
    confirmation dialog (`data-ob-book`); their accessible name/title carry the status (and who booked, when the
    privacy setting allows). Zoom with buttons, Ctrl/⌘ + wheel or pinch; drag pans once zoomed; a drag never books.
    The grid stays below as the complete, keyboard-friendly list (desks not on the plan are counted in a hint).
- **Consequences:** marker and area positions are inline `style` attributes – T22's CSP must allow them (or the
  positions move to a script). Large floors with many desks get small markers on phones (zoom helps). A second plan
  per floor needs: relax the index, a plan picker in the editor and the views.

## ADR-039 – Audit log viewer (T19)
- **Date:** 2026-11-26 · **Status:** Accepted
- **Decision:**
  - **Who:** Global Admins and Site Admins (folder policy `RequireSiteOrGlobalAdmin` on `/Admin/Audit` + check in
    `AuditQueries`), same scope rule as the System Logs portal (ADR-037): Site Admins see entries whose `site_id` is a
    site they administer; entries **without a site** (users, global policy, app settings, Global Admin groups/roles)
    are Global Admin only; a detail page outside the scope answers 403 (decided from the stored `site_id`). **Site
    Managers have no access** – the audit shows who booked/changed what (usernames) beyond location management. Can be
    opened to Site Managers later (own sites, location/booking types only) if the owner wants it.
  - **Filters** (GET query, AND): entity type (list = every `IAudited` domain class, found by reflection – no hardcoded
    list), entity id (exact; Guids normalized), action, acting user (substring), site / no site, UTC date range,
    correlation id. Unknown values are ignored; an end date before the start date is a form error.
  - **Entity history:** `/Admin/Audit?type=Desk&id=<guid>`; "History" links on site, building, floor, area and desk
    pages and next to each booking in the occupancy view – rendered only for Global Admins and Site Admins of the site.
  - **Labels:** the list shows a readable name per entity (desk code, site name, "desk · user" for bookings, …), looked
    up with one query per entity type on the page; deleted entities fall back to a name in the entry's own values
    (`Code`, `Name`, `GroupName`, …), else a short id.
  - **Diff:** created → values when created; deleted → values before; updates → before/after side by side. Strings
    unquoted, other JSON as stored, ISO timestamps with offset shown as UTC. Values order = jsonb order.
  - **Time:** UTC (as ADR-037). **Paging:** offset, 50 per page, `timestamp DESC, id DESC`; up to 100 related entries.
  - Links: "changes in the same request" (`?cid=`) and "system log entries" (`/Admin/Logs?cid=`, filtered by the logs
    portal's own scope). Viewing the audit is not itself audited; denied access is logged as Warning (module `Admin`).
- **Consequences:** No new indexes (existing ones on `timestamp`, `(entity_type, entity_id)`, `site_id`); user filter
  is an unindexed substring search – acceptable for the retention-bounded table (T20, revisit in T25).

## ADR-040 – Desk labels on floor plans: per-site setting (T17e)
- **Date:** 2026-11-26 · **Status:** Accepted
- **Context:** The owner finds desk codes on the plan markers rarely relevant, but other offices may want them.
- **Decision:** `sites.show_desk_labels_on_plan` (`Site.ShowDeskLabelsOnPlan`), **default false** for new and existing
  sites, edited on the site form next to the privacy setting – same access as other site settings (Global Admin, Site
  Admin of the site; Site Managers cannot edit sites, ADR-032), audited with the site. `FloorPlanQueries` carries it in
  `FloorPlanLayout.ShowDeskLabels`; the `_FloorPlan` partial renders markers without text (`is-unlabelled`: a coloured
  dot, 1.15rem / 1rem on phones) when it is off. The code stays in the marker's title, accessible name and the booking
  dialog, so nothing is lost for keyboard / screen reader users; the grid below the plan is unchanged. The plan editor
  (`floor-plan-editor.js`) always shows codes – admins need them to place desks.
- **Consequences:** Unlabelled dots are small touch targets on phones (≈ 16 px); zoom helps. T17f adds desk details to
  the booking dialog opened from a dot.

## ADR-041 – Desk equipment tags, desk notes and the desk details dialog (T17f)
- **Date:** 2026-11-26 · **Status:** Accepted (product owner: tags + free text, details in the existing booking dialog)
- **Decision:**
  - **Model:** `EquipmentTag` per site (name unique per site, case-insensitive pre-check + unique index; sort order;
    soft delete) and `DeskEquipment` (desk ↔ tag, unique pair, hard-deleted when unticked – nothing references it).
    `Desk.Note`: optional plain text, max 500 characters, trimmed, line breaks kept (`\n`). All audited; the site of a
    `DeskEquipment` entry is resolved through its desk.
  - **Access:** like the location hierarchy (ADR-032) – Global Admins, Site Admins and Site Managers of the site
    (`IEquipmentAdminService`, `CanManageSite` on the site read from the database). Pages `/Admin/Sites/{siteId}/Equipment`
    (list, add, deactivate/reactivate, delete) and `/Admin/Sites/Equipment/{id}/Edit`; linked from the site page (also
    for Site Managers).
  - **Lifecycle:** a tag no desk uses can be deleted; a used tag is deactivated – it disappears from the booking dialog
    and is no longer offered on desk forms, but desks keep the assignment (reactivating restores it).
  - **Tagging desks:** checkboxes + note on the desk create/edit form (`DeskInput.EquipmentTagIds`/`Note`; `null` tags =
    unchanged). Every tag must belong to the desk's site (otherwise rejected); a tag not yet on the desk must be active.
    Not on the bulk-add form. The area page lists each desk's active tags.
  - **Dialog:** on the booking and reschedule pages **every** desk (grid tile and plan marker) opens the existing dialog.
    Free desks (slot bookable) show the book/move button; booked, own and not-bookable desks open it with details only
    (status incl. who booked when visible, no submit button). Details: code/name, area, active tags (display order),
    note, where/when. Tiles/markers of desks that cannot be booked are `<button>`s (keyboard accessible). The details
    come from a JSON data block per page (`<script type="application/json">`, `Json.Serialize` escapes `<`, `>`, `&`)
    and `booking.js` inserts them with `textContent` only – no HTML from user data. The occupancy view is unchanged
    (no dialog there).
- **Consequences:** Filtering desks by tag is backlog. T22's CSP: the JSON data block is not executed and needs no
  `script-src` exception. Without JavaScript the details are not shown (the grid and inline confirmation still work).

## ADR-042 – Desks as sized, rotatable shapes on floor plans (T17g)
- **Date:** 2026-11-26 · **Status:** Accepted (product owner 2026-11-26: size by dragging corners + "apply size to
  selected desks", free rotation with snap, fill style per site)
- **Decision:**
  - **Model:** `FloorPlanDesk.Width`/`Height` (nullable, fractions of the image **width** – also the height – so a shape
    keeps its proportions when rotated on a non-square image; 0.002–0.5, both or none, DB check constraint) and
    `Rotation` (degrees clockwise, normalised to 0 <= r < 360 with 1 decimal by `PlanRotation.Normalize`; 0 without a
    shape). No size = the existing dot/label marker, so existing layouts are unchanged. Saved and audited with the
    layout (same access, validation and row-version conflict handling as ADR-038); the editor posts `w`/`h`/`r` per desk.
  - **Site setting:** `sites.plan_desk_fill` (`PlanDeskFill`: `Translucent` default – status colour over the drawing with
    a clear border – or `Solid`), edited on the site form next to T17e's label setting: Global Admin and the site's Site
    Admins (Site Managers cannot edit sites, ADR-032), audited with the site.
  - **Editor:** "Draw as shape" (default = last used size), corner handles resize with the opposite corner fixed (in
    the rotated frame), a round handle rotates and **snaps to 0/90/180/270° within 5°** (Alt = free); numeric fields for
    width/depth (% of plan width) and rotation; Alt + arrows resize, `[`/`]` rotate 1° (Shift 15°); "Reset to dot".
    Ctrl/⌘/Shift + click multi-selects desks (list or plan) – drag/arrow keys move them together, Delete removes them,
    "Apply this size / rotation" copies the last selected desk's values. Snapping is client-side only.
  - **Viewing:** a shape is positioned by its centre (`left`/`top`), `width` in % and `aspect-ratio` w/h, rotated via a
    CSS variable (`--ob-desk-rot`); it zooms with the plan while border, label and focus ring keep their screen size.
    The code (when T17e's setting is on) sits upright in the centre. Status stays in title / accessible name; unbookable
    desks are hatched. An invisible `::before` hit area (1.5 rem, 2.25 rem on touch screens) keeps tiny desks tappable.
- **Consequences:** Marker styles stay inline (`style` incl. `aspect-ratio` and a custom property) – T22's CSP must
  allow inline styles (already noted in ADR-038). Shapes may overlap; hit areas of very small neighbouring desks can
  overlap too – zoom helps. Creating/copying desks on the plan follows in T17h.

---

## ADR-043 – Creating, copying and deleting desks in the floor plan editor (T17h)
- **Date:** 2026-11-26 · **Status:** Accepted (product owner 2026-11-26: plans often have no desks drawn, so the editor
  should be the main place to lay out desks; same rules as the area pages)
- **Decision:**
  - **Saved with the layout, one transaction.** Desks made, copied or deleted in the editor exist only in the browser
    until "Save layout"; the layout JSON then carries `newDesks` (`areaId`, `code`, position/shape), `deleteDesks` and
    `deactivateDesks` next to the placements. `FloorPlanAdminService.SaveLayoutAsync` validates everything and writes it
    with one `SaveChanges` (desks, placements, equipment removals, audit rows) – an abandoned editor leaves no orphan
    desks, a rejected save changes nothing (all or nothing). Same row-version conflict handling as ADR-038.
  - **Same rules as the area pages:** access = `CanManageSite` for the floor's site read from the database (Global
    Admin, Site Admin, Site Manager); a new desk's area must be on **this** floor (other floors/sites rejected); codes go
    through `Desk.Create` (upper case, no whitespace, max 20) and must be unique on the site (pre-check + unique index;
    two new desks with the same code rejected). Only never-booked desks are deleted (with placement and equipment);
    a desk with bookings is rejected for deletion and can only be deactivated (keeps its place on the plan so a
    reactivation restores it; booking views hide inactive desks). A deleted desk may not also be placed in the same save.
    Audit comes from the tracked changes (Desk Created/Deleted/Deactivated, FloorPlanDesk Created/Deleted).
  - **Editor:** "Add desks" mode – click the plan for a dot desk, drag for a shape (rotation 0); the area is the
    smallest area rectangle under the desk, else the area chosen in the add panel; the code is suggested as the next free
    code after the highest-numbered code of the area's series (`1S05` → `1S06`, zero padding kept, codes of the whole
    site skipped – the editor gets the site's codes), `D01`… for an empty area; code and area are editable for new desks
    and checked client-side before saving. "Copy" (Ctrl + D for one copy) makes count × the selection in a direction
    (right/down/left/up) with a spacing in % of the plan width, defaulting to the selection's extent so copies lie edge
    to edge; copies keep size, rotation and area and get the next free codes of their source's series. "Delete desk"
    asks for confirmation, then marks desks "Delete on save" or – booked ones – "Deactivate on save"; the button becomes
    "Undo" for a marked selection. "Remove from plan" stays separate (takes a desk off the plan only; drops a new desk).
- **Consequences:** Code suggestion is client-side only (the server just validates). Codes freed by deleting a desk can
  be reused only after that save. Renaming existing desks or editing other desk fields stays on the desk page.

## ADR-044 – Demo login + Cloudflare quick tunnel for the PoC test (T17c)
- **Date:** 2026-11-26 · **Status:** Accepted (product owner 2026-11-26: no Cloudflare account/domain → quick tunnel;
  the tunnel client may only reach the OfficeBooking site, nothing else in the lab)
- **Context:** ADR-023 planned a named tunnel with **Cloudflare Access** in front. That needs a Cloudflare account with a
  domain, which the product owner does not have. A *quick tunnel* (`*.trycloudflare.com`) needs no account but cannot
  have Access, and gets a new random address on every start.
- **Decision:**
  - **App:** `/templogin` (Razor page, anonymous) + cookie scheme `DemoLogin` (`ob.demo-auth`: HttpOnly, Secure,
    SameSite=Lax, 8 h sliding, never past `ExpiresAt`). The policy scheme selector forwards to it for requests whose
    host matches `DemoLogin:Hosts` (exact name or `*.domain.tld`) while `DemoLogin:Enabled` – those requests never get
    a Negotiate challenge or impersonation; unauthenticated ones are redirected to the login page. Every other host is
    unchanged (Windows auth; `/templogin` = 404). Every request re-validates the session (enabled, before `ExpiresAt`,
    demo host, account still configured) and signs out otherwise; after `ExpiresAt` the page shows "The demo has ended".
  - **Accounts:** configuration only (`DemoLogin:Accounts`: username, display name, fictional SID, PBKDF2-SHA256 hash
    with ≥ 100 000 iterations – `deploy/New-DemoLoginAccount.ps1` makes 600 000 and a 24-character random password).
    The principal is `DEMO\username` + SID, so provisioning, roles and audit work unchanged; a directory decorator
    answers the demo SIDs from configuration (display name) instead of AD. Roles are granted in the app's admin pages
    like for anyone else. Startup fails on invalid configuration (missing end date, `*`/`*.com` hosts, weak/malformed
    hashes, duplicate usernames/SIDs). Unknown usernames cost the same PBKDF2 time as known ones.
  - **Protections without Access:** long random passwords, never AD passwords (the form cannot be used to guess or lock
    out domain accounts); fixed-window rate limit on the login POST per client IP (10 per 5 min, 429); antiforgery;
    login success/failure logged (Warning on failure, with client IP); amber "Demo login" banner with sign-out; end date
    required and limited to 45 days ahead by `deploy/Set-DemoLogin.ps1` (90 max).
  - **Server settings:** the section lives in the optional `appsettings.DemoLogin.json` next to the server settings
    file (loaded right after it), written by `deploy/Set-DemoLogin.ps1` with the same ACL – the installer, which rewrites
    `appsettings.Server.json`, never touches it; `-Disable` (or deleting the file) switches the demo off.
  - **Tunnel isolation** (`deploy/DemoTunnel.ps1`): cloudflared runs as a scheduled task under `LOCAL SERVICE` with a
    single origin `http://127.0.0.1:<port>` – an IIS binding of the OfficeBooking site on **loopback only**, so no
    other site can be reached and nobody on the network can use the plain-HTTP binding. No config file, no account
    credentials, no private-network (WARP) routing. Windows Firewall blocks the cloudflared binary outbound to all
    private, CGNAT, link-local and multicast ranges (IPv4 + IPv6) except the configured DNS servers on port 53
    (cloudflared resolves names itself), and all inbound. Verified in the lab: from that binary path the DC, PostgreSQL,
    client VM, the host LAN and router are unreachable; loopback origin and the internet work.
  - **Forwarded headers** (`X-Forwarded-For/-Proto`) are honoured only when the demo login is enabled and only from
    loopback proxies (framework default), so the app sees the visitor's IP and `https` behind the tunnel.
- **Consequences:** The public address changes on every tunnel start (testers need the new link; the host pattern
  `*.trycloudflare.com` keeps the app configuration stable). Quick tunnels have no uptime guarantee and Cloudflare
  rate-limits creating them (HTTP 429 after several restarts in a short time). Anyone with the link reaches the login
  form – the passwords are the protection. With a Cloudflare account later, switch to a named tunnel + Access (the app
  part stays; set `Hosts` to the fixed name). Removal is part of T17d.

---

## ADR-045 – Areas in the floor plan editor; editor workspace with zoom and pan (T17i)
- **Date:** 2026-11-27 · **Status:** Accepted (product owner 2026-11-27, first PoC test: leaving the editor to create an
  area was confusing; the map was too small to place ~20 desks precisely)
- **Decision:**
  - **Areas created and renamed in the editor, saved with the layout.** "New area" adds an area in the browser (name in
    the side panel, rectangle drawn on the plan – also on top of other areas' rectangles while it has none). The layout
    JSON carries `newAreas` (`key`, `name`) and `renameAreas` (`id`, `name`). A new area's `key` is a random v4 id made in
    the browser; the same layout uses it as the area id of its rectangle and of its new desks. The server creates the
    area (`Area.Create`, appended to the floor's order), swaps the key for the real id and saves everything in the one
    `SaveChanges` of ADR-043 (all or nothing, audited through tracked changes). A key that is the id of any existing area
    is refused, so a layout cannot point at another floor's area through it.
  - **Same rules as the floor page:** access = `CanManageSite` of the floor's site from the database; name trimmed,
    required, max 100, unique on the floor ignoring case – among existing, renamed and new areas together; only areas of
    this floor can be renamed. Two areas swapping names in one save is refused with a hint (the unique index would trip
    halfway) – rename in two saves. Deactivating/deleting an area and its sort order stay on the area/floor pages (the
    editor links to the area page).
  - **Workspace:** the editor page uses the full window width (`ViewData["WideLayout"]`); the plan viewport fills the
    window height on desktop, the side panel sits beside it (sticky, can be hidden – remembered in `localStorage`) and a
    full-screen mode covers the window. A toolbar Save button appears when the panel's is out of reach; Ctrl + S saves.
    With a plan, the image card is one line (replace/remove fold out).
  - **Zoom & pan** (`floor-plan.js`, shared with the booking pages): the image is fitted inside the viewport and centred
    ("contain"), so viewports need not follow the image's proportions; two-finger pan while pinching. Editor only: plain
    mouse wheel zooms at the pointer, max zoom 16× (booking pages 8×), pan with the middle mouse button or Space + drag
    (and, zoomed in, by dragging an empty spot as before), zoom level shown (click = fit), zoom to the selection (Z),
    keys + / − / 0 / F, an overview map (visible part framed; click or drag to move there).
  - **Selection and undo** (owner feedback the same day): a click on an empty spot places a selected desk only while it
    is not on the plan yet – otherwise it clears the selection (a stray click never moves placed desks). Resizing one of
    several selected shapes changes all of them by the same width/depth, each around its own centre and keeping its
    own rotation; the rotation handle turns only the dragged desk ("Apply this rotation" copies an angle). Undo/redo
    (Ctrl + Z, Ctrl + Y / Ctrl + Shift + Z, toolbar buttons) works on the unsaved layout with snapshots of all desks
    and areas (new ones included), up to 200 steps; typing a code/name or holding an arrow key is one step; text fields
    keep their own undo. Snapping/alignment is a separate task (T17j).
- **Consequences:** Booking and occupancy plans keep Ctrl + wheel (a plain wheel scrolls those pages). On desktop the
  page scrolls to the editor on load so the plan fits the window. No migration.

## ADR-046 – Site access for booking: grants to AD groups and users (T17k)
- **Date:** 2026-11-27 · **Status:** Accepted (decisions by the product owner; implementation in T17k)
- **Context:** Until now every signed-in user could book on every active site with desks; roles (ADR-025/032) only
  control administration. Organisations with several offices want people to see and book only their own office(s).
- **Decision:**
  - Per site, **access grants** to AD groups (normal case) and to single users (exceptions, e.g. someone visiting
    another office). Each grant is *until further notice* or has an *end date*. Managed by Site Admins / Global Admins
    on the site's Access page; audited.
  - **Closed by default:** a site without grants is bookable by nobody except the admins/managers of that site and
    Global Admins – a new site does not appear for everyone while it is being set up.
  - **Hidden:** users only see sites they can reach (site pickers, booking, occupancy, floor plans); the booking
    service rejects other sites server-side.
  - **Losing access:** when removing a grant or giving it an end date, the admin chooses whether the affected users'
    future bookings on that site (after the end date) are kept or cancelled. After the end date nobody can book through
    that grant, and no booking can be made for dates after it. Access through another grant still counts.
  - **Home site:** exactly one reachable site → that is the home site; several → the user's choice (default: first).
- **Implementation (T17k, 2026-11-27):** `site_access_grants` (one per site and user / site and group); grants are
  resolved at sign-in together with the roles (`UserAccess.BookingSites`, merged per site: until further notice wins,
  else the latest last day) and carried as `ob:booking_site` claims (`siteId|yyyy-MM-dd`); a grant change invalidates the
  user's (user grant) or everyone's (group grant) cached access. `IAccessScope.CanBookOnSite(site, day)` /
  `SiteReach` decide in the site's time zone: site lists, floor availability, floor plans/images and occupancy are
  filtered (unreachable = not found), `BookingService` refuses create/reschedule for oneself without access and after
  the last day (`PolicyViolationCode.AccessEnded`); the booking date picker stops at the last day. Cancelling one's own
  booking is always possible. Admin page `/Admin/Sites/{id}/BookingAccess` ("Who can book", Site Admins + Global Admins):
  add group/person with an optional last day, change the last day, remove – each change can cancel the future bookings
  that no other grant or role of their owner covers (owners' access resolved again after saving; for a group grant the
  directory must answer, otherwise bookings are kept and a warning is shown). Home site: the profile offers a choice
  only with access to several sites (stored in `users.home_site_id`, must be reachable); booking and occupancy open on
  it. A manager booking for someone else is not limited by that person's grants.
- **Consequences:** Shipping T17k closes existing sites until grants are added – the rollout needs grants per site
  (lab: the demo users on the owner's test site). Demo users have no AD groups, so they get user grants. Development data: the
  fake directory puts every user in `Domain Users` (as AD does); seeded sites are granted to `OB-Alpha-Staff` /
  `OB-Beta-Staff`, test.user1 also to Site Beta. Integration-test sites are granted to `Domain Users`.

## ADR-047 – Floor plan editor: snap to grid, align and distribute (T17j)
- **Date:** 2026-11-30 · **Status:** Accepted (product owner 2026-11-30: start with a grid; snapping to neighbouring
  desks, equal spacing and area edges later – T17l; only 0/90/180/270° desks snap, a multi-selection snaps by its
  bounding box; align + distribute buttons; checkbox on by default + Alt to drag freely)
- **Decision:**
  - **Grid:** square cells in plan-width units (0.25 / 0.5 / 1 / 2 % of the image width, default 0.5 %) – cells stay
    square on non-square plans and match the desk-size unit (ADR-042). Snapping is a fixed grid, not a screen-pixel
    distance, so it behaves the same at every zoom level.
  - **What snaps:** moving desks – the nearer edge of the bounding box (per axis) of the dragged desk or the whole
    selection lands on a grid line, a dot's centre does; resizing – the dragged corner lands on a grid crossing (the
    opposite corner stays put); new desks (click = dot centre, drag = both corners), placing an unplaced desk, drawing and
    moving area rectangles. Desks rotated off 0/90/180/270° are never snapped (nor a selection containing one). Arrow
    keys keep their fixed steps (fine adjustment). Alt during a drag = free.
  - **Visual:** the grid is drawn only while a snapping drag is under way (1 screen pixel lines; thinned to every 2nd,
    4th, … line when cells would be under 8 px on screen).
  - **Setting:** "Snap" toggle + grid size in the editor toolbar, remembered per browser (`localStorage`
    `ob.planEditor.snap` / `ob.planEditor.grid`), default on.
  - **Align/Distribute** (2+ placed desks selected): align left/centre/right/top/middle/bottom against the selection's
    bounding box, using each desk's axis-aligned bounding box (dots are points); distribute 3+ desks with equal gaps
    between the outermost ones. One undo step each.
- **Consequences:** Client-side only (`floor-plan-editor.js`), no server, schema or API change – positions are saved
  with "Save layout" as before. Existing layouts are not moved onto the grid until a desk is dragged.
- **Extension – object snapping (T17l, 2026-12-01;** product owner: separate toggles for grid and objects**):**
  - **Toolbar:** "Grid" (the former "Snap", same `ob.planEditor.snap` key) with the grid size, and "Objects"
    (`ob.planEditor.snapObjects`), both on by default and remembered per browser. Alt = free for both.
  - **What snaps:** moving a desk or a multi-selection (by its bounding box, same right-angle rule as above). Per axis
    the nearest target within **6 screen pixels** (independent of zoom) wins; a tie goes to the target nearer across
    the axis. Targets: another placed desk's left/centre/right (top/middle/bottom) lined up with the same feature of the
    dragged box; **edge to edge** (no gap) with a desk in the same row/column; **equal spacing** – the gap between the
    two nearest neighbours on one side of the row/column repeated, or centred between the nearest neighbour on each
    side; the **inside edges of the area rectangle** the box's centre is in. Dots count as points (centre lines and
    spacing only – no edge-to-edge or area edges for a lone dot). Moving desks, desks marked for deletion and rotated
    desks are not targets.
  - **Object snap wins over the grid** on that axis; the grid applies when no object is in reach (or Objects is off).
  - **Guides:** pink 1-pixel lines along every lined-up edge/centre (spanning the dragged box and all desks/area edges
    on that line) and 2-pixel gap markers with end ticks just outside the row/column for equal spacing.
  - Resizing, drawing new desks/areas and moving area rectangles still snap to the grid only (object snapping there
    can be added later if needed). Client-side only, no server change.

## ADR-048 – Booking on behalf of others and for external guests (T17m)
- **Date:** 2026-12-01 · **Status:** Accepted (decisions by the product owner; implementation in T17m)
- **Context:** Site Managers, Site Admins and Global Admins must be able to book for someone else and, when needed,
  several desks at the same time – e.g. for external visitors who have no domain account. One internal user may not
  hold overlapping bookings (answered 2026-11-24, enforced by the `user_id` exclusion constraint).
- **Decision:**
  - Only those who manage the desk's site (`CanManageSite`) may book for another user or for a guest.
  - **Guest booking** = free-text guest name (+ optional company/note) on the booking and an internal **host**
    (`user_id`, default the person booking) who is responsible. No guest register (keeps personal data minimal).
  - **Several desks at once only through guests:** the per-user overlap rule stays for internal people; guest bookings
    are exempt from it (the DB constraint applies only to bookings without a guest name), so a host can have many
    guest desks in the same slot. The desk overlap rule is unchanged.
  - **Policy applies, quota does not:** the site's booking policy applies to all bookings; guest bookings do not count
    towards `MaxActiveBookingsPerUser`. Bookings for an internal colleague count towards the colleague's quota.
  - **Display:** "Guest: name" wherever a booker's name is shown, following the site's "show who booked" setting
    (ADR-036); managers of the site always see guest name and host. The host sees guest bookings in My bookings.
  - Guest names are personal data: not written to logs or the outbox payload.
- **Implementation (T17m, 2026-12-01):** `Booking.CreateForGuest` (`guest_name`, `guest_company`, max 100 each),
  migration `GuestBookings` (user overlap constraint `WHERE status = 'Active' AND guest_name IS NULL`).
  `CreateBookingInput` takes `ForUserId` (colleague or host) and `GuestInput`; guest bookings lock only the desk, skip the
  user overlap pre-check and the quota (they are also left out of every user's quota count). A host's own guest booking
  is changed by the host as owner (cutoff applies) – also moved without quota/own-overlap checks. Removing a site access
  grant never cancels guest bookings (made by managers, not bound to the host's access – like other bookings for
  someone else, ADR-046). Outbox payload gets `isGuest` (no name). Display: `BookedByVisibility.Label` → "Guest: name
  (company)" plus " – host X" for managers of the site; the host always sees the guest's name; a guest desk is "Booked",
  never "Yours". Booking page: for managers of the site (`FloorAvailability.CanManage`) the dialog and the no-JavaScript
  confirmation get "Book for: Me / Colleague / Guest"; the person picker is an `<input list>` filled from
  `?handler=Users` (`IBookingUserLookup`: active users, display name or sign-in name contains the term, ≥ 2 characters,
  10 results, managers of the site only) and resolved on post from "Display Name (DOMAIN\name)", a sign-in name or a
  unique display name (authorized against the desk's site from the database). A manager whose own quota is used up can
  still book for others (`CanBookForOthers`); "Me" is then disabled with the reason. My bookings shows a guest badge.
- **Consequences:** schema change on `bookings` + changed exclusion constraint (a SQL Server provider must filter the
  user overlap check the same way). Guest names are anonymised after a configurable period (T20, ADR-051). Managers see bookings
  they made for colleagues only on the floor (and the colleague in My bookings) – a site-wide booking list for managers
  is a separate task (T17n, ADR-049).

## ADR-049 – Site bookings list, site users and "Find colleague" (T17n, T17o)
- **Date:** 2026-12-01 · **Status:** Accepted (decisions by the product owner; implementation in T17n/T17o)
- **Context:** Admins and managers had no overview of the bookings and users of their sites (bookings made for others
  were hard to find after T17m), and users asked for a way to see where a colleague sits.
- **Decision:**
  - **Bookings list per site** for Site Managers, Site Admins of the site and Global Admins: filter by date range,
    floor, status and person/guest name; cancel and move from the list (`BookingService` rules for managers).
  - **Users who can book on the site** (via group grant, user grant or role) with how they reach it and their upcoming
    bookings count; a user links to their bookings in the list. Also for Site Managers (read only) – `/Admin/Users`
    stays Site Admin / Global Admin only (ADR-032).
  - **Find colleague** for everyone: a page (next 14 days of a colleague's bookings) plus a highlighted desk on the floor
    plan/grid when following its link. Only sites the searcher reaches and where names are visible
    (`BookedByVisibility`); internal users only, guests are not searchable.
- **Consequences:** Site Managers get a user list for the first time (limited to their sites). Group grants need group
  member lookup for the users list – only users who signed in once can be listed.
- **Implementation (T17n, 2026-12-01):** admin entry "Site bookings" → `/Admin/Bookings?site=` (site picker; default =
  home site if managed, else the first active one) and `/Admin/Bookings/People?site=`; links on the site page. Default
  range today … today + 7 (max 366 days), status Active, 25 per page; "Booked by" = the `created_by` user's display
  name. Cancel posts to `IBookingService.CancelAsync` (manager role → no cutoff) with a confirm prompt; Move opens the
  existing reschedule page with a local `returnUrl`, same floor/site rules as reschedule. People list: active users
  only, grants whose last day has passed are left out, roles include Site Admin/Manager of the site and Global Admins
  (assigned, GUI group mapping, configured group). Group members come from a new directory call (nested + primary
  group); when the directory cannot answer, the group is named in a warning and users with upcoming bookings on the
  site that nothing else explains are listed as "Has bookings here – group membership not checked". Site Admins / Global
  Admins get a link to the user admin page; Site Managers do not (ADR-032). No caching of group members yet (T25).
- **Implementation (T17o, 2026-12-01):** page "Find colleague" `/Colleagues?q=` in the main menu for every signed-in
  user. Search on the **display name only** (the sign-in name is not searchable, so it cannot be probed), active users,
  at least 2 characters, at most 20 people per search (result cap instead of a rate limit; "type more" hint). Per
  person: active, non-guest bookings that have not ended and start within 14 days from now, only on active sites the
  searcher reaches today (`SiteReach`) and where names are visible to them (`BookedByVisibility` – managers of a hiding
  site included); the searcher's own bookings always. A person whose bookings are all hidden is listed with "no
  bookings you can see" – indistinguishable from not having booked. "Show on floor" opens the booking page for the
  booking's floor, date and slot (custom times when the policy allows, else the closest slot) with
  `highlight={deskId}`: a coloured, briefly pulsing ring on the plan marker and the grid tile, "(highlighted)" in the
  accessible names, an info note, and the plan zoomed to the desk. The highlight parameter is display only and kept
  in the desk links of that page; an id not on the floor is ignored.

## ADR-050 – Booking conveniences: cancel several, day arrows, book several days (T17p)
- **Date:** 2026-12-01 · **Status:** Accepted (requested by the product owner after the first PoC feedback)
- **Context:** Testers asked for (1) checkboxes on "My bookings" to cancel several bookings at once, (2) previous/next
  day arrows on "Book a desk" like on the occupancy page, and (3) booking the same desk on several days ("Book more
  than one day" that expands to one checkbox per day of the bookable window).
- **Decision:**
  - **Each day / each cancellation is its own booking command** (`IBookingService.CreateAsync` / `CancelAsync` in a
    loop from the page). No new batch command, no all-or-nothing transaction: every rule (policy, quota, overlap, site
    access, managers' rights, audit, outbox) stays exactly as for one booking, and a day that fails (desk taken,
    quota reached, …) does not stop the others. One toast reports what succeeded and, grouped by reason, what did not
    (success / warning when some failed / error when none succeeded).
  - **Multi-day picker:** same desk and same slot (full day, half day or custom times) on each picked day, from today to
    the last bookable day of the policy (shortened by a grant's last day, T17k), **at most 56 days (8 weeks)** shown,
    weekends left out when the policy does not allow them. Each day shows its status for that desk – free, booked,
    already yours, or closed with the policy message; a day on which the user already has another desk is marked
    ("You have desk X then") and cannot be picked for oneself, but managers may pick it for a colleague or guest.
    The quota is not pre-checked per day (it depends on how many days are picked) – the result reports it. Works for
    oneself, colleagues and guests (T17m) alike; at most 56 dates per post.
  - **Day arrows** (previous / Today / next) keep floor and slot, skip weekends when they are not bookable and are
    disabled outside today … last bookable day. "Today" = the first bookable day from today.
  - **Cancel several:** a checkbox on every changeable upcoming booking (only when the page has at least two), "Select
    all", "Cancel selected (n)" → confirmation dialog listing them (without JavaScript an inline confirmation page).
    Each cancellation carries the row version the user saw; selection is per list page (20).
- **Consequences:** No schema change. A multi-day booking is N independent bookings: they are moved and cancelled one by
  one (or with the new bulk cancel) – there is no "series". Recurring bookings (backlog) remain a separate topic.
- **Implementation:** `IDeskAvailabilityQueries.GetDeskDaysAsync` (`DeskDays`/`DeskDay`, `MaxPickerDays = 56`); booking
  page `?handler=DeskDays&desk=&date=&slot=[&start&end]` (JSON for the dialog; 404 for a desk the user cannot book),
  `BookDeskForm.Dates`, `DayRoute`, partial `_DeskDays` (inline confirmation); `MyBookings` handler `CancelSelected`
  (`Selected`, `RowVersions[id]`, `Confirmed`); `BookingDisplay.AddBatchOutcome`. JS in `booking.js` / `my-bookings.js`.


## ADR-051 – Retention, system settings and guest name anonymisation (T20)
- **Date:** 2026-12-01 · **Status:** Accepted (guest anonymisation decided by the product owner)
- **Context:** `system_logs`, `audit_entries` and the rolling log files grow without limit, and guest bookings keep an
  external person's name and company forever (ADR-048) – GDPR storage limitation (SECURITY.md).
- **Decision:**
  - Settings in `app_settings`, edited by Global Admins on `/Admin/Settings` (whole days):
    `Logging:RetentionDays` (default 90, 1–3650), `Logging:FileRetentionDays` (31, 1–3650), `Audit:RetentionDays`
    (730, 30–3650), `Bookings:GuestDataRetentionDays` (90, 1–3650). **Defaults live in code** (`SystemSettingKeys`):
    a missing or invalid row means the default, so new installations need no seed. Saving stores a row only when the
    value differs from the stored one (or, without a row, from the default). The form carries a version stamp of all
    four rows; a change by someone else meanwhile is a conflict.
  - `RetentionCleanupJob` (hosted service, Infrastructure) runs `IRetentionCleanupService` 5 minutes after start and
    then daily (`Retention:Enabled/InitialDelay/Interval/BatchSize`; disabled in tests). Global Admins can also run it
    from the settings page. One run at a time per process; each part runs even if another part fails.
    - `system_logs` / `audit_entries` (append-only, not `IAudited`): batched `ExecuteDelete` by `timestamp`.
    - Log files: only files named like the Serilog file sink's rolled files (`{prefix}{digits}[_NNN]{ext}` in its
      folder) last written before the cutoff; other files are never touched. Serilog's `retainedFileCountLimit` stays as
      an extra cap.
    - **Guest bookings** that ended longer ago than the period (any status): name → `(anonymised)`, company cleared,
      via tracked changes in batches. Booking, host and history stay; it is still a guest booking (exempt from the user
      overlap constraint). The audit row has action `GuestAnonymized`, actor `system` and **no old values**, so the name
      is not copied into a fresh audit row. Older audit rows containing the name disappear with audit retention
      (owner's choice – audit history is not rewritten).
  - Each run logs one Information event (module `Retention`, action `Cleanup`) with counts and periods; no personal data.
- **Consequences:** no migration. Deleting audit rows is itself not audited (the run log records the counts). Several
  app instances could run the cleanup at the same time – harmless (idempotent). The guest query has no dedicated index
  (daily batch; revisit in T25).
## ADR-052 – Admin dashboard (T21)
- **Date:** 2026-12-01 · **Status:** Accepted
- **Context:** REQUIREMENTS asks for an admin dashboard with number of bookings, most used desks, most active users,
  occupancy statistics and site utilization. The occupancy counting rules already exist (ADR-036).
- **Decision:**
  - **Who:** Site Managers, Site Admins and Global Admins (folder policy `RequireAnyAdmin`), for the sites they manage
    (`CanManageSite`; site read from the DB – a foreign `site` id → 403, unknown → 404). Managers already see every
    booking and name of their sites (ADR-049), so the top lists show nothing new to them. Only AD display names.
  - **Filter:** site (or "All sites" = every *active* site in scope; preselected when the user has a single site) and a
    site-local date range – default the last 30 days up to today, max 366 days, reversed dates swapped, dates more than
    5 years away → default. Shortcuts: last 7/30 days, this/last month, next 14 days.
  - **Counting rules:** a booking belongs to the period when it *starts* on one of its site-local days; cancelled ones
    are counted separately; guest bookings count as bookings but not for their host in "most active users" (active users
    = distinct users with an own booking). Occupancy per site-local day as in ADR-036 (current desks – there is no desk
    history). **Averages only count open days**: days the site's effective booking policy allows (weekends only with
    `AllowWeekends`); closed days are greyed in the chart/table. Average = occupied desk-days / capacity desk-days.
    "Most used desks" = most occupied days, then most bookings (top 10, incl. desks deactivated since). Utilization: one
    row per site (all sites) or per floor (one site) with desks, bookings, average and busiest-day percent.
  - **Implementation:** `Admin/Dashboard/DashboardQueries` loads the desks and a narrow projection of the period's
    bookings and aggregates in memory with each site's own DST-correct day boundaries (portable, no provider SQL).
  - **Chart:** Chart.js 4.6.2 vendored in `wwwroot/lib/chart.js`; `js/dashboard.js` reads a JSON data block
    (`<script type="application/json">`, no inline script). Without JavaScript the daily table ("Show as table") and all
    figures remain server-rendered.
- **Consequences:** no migration. A year on a very large site loads many booking rows (one per booking) – measure in
  T25 and move the aggregation to SQL/materialized views if needed. Capacity history (desks added/removed during the
  period) is not modelled.

## ADR-053 – Role model v2: Power User, Site Manager, Group Manager and teams (T26–T29)
- **Date:** 2026-12-01 · **Status:** Accepted (decisions by the product owner; implementation in T26–T29)
- **Context:** The product owner wants roles for people who organise booking without administering the site: someone
  who books for others and for guests on a whole site, a line manager responsible for a team on a site, and someone
  who follows attendance for the whole site. The Site Manager role of ADR-032 mixes booking management with location
  administration (buildings … desks, floor plans), which the owner now sees as an admin function.
- **Decision:** per-site roles, each assigned to single users (Power User, Site Manager also to AD groups like today)
  by Site Admins of the site or Global Admins; changes audited and applied immediately (ADR-032 cache rules).

  | Capability (on the role's site) | Group Manager | Power User | Site Manager | Site Admin | Global Admin |
  |---|---|---|---|---|---|
  | Book for others | own team | whole site | whole site | whole site | all sites |
  | Book for guests (host: self or a person they may book for) | yes | yes | yes | yes | yes |
  | Always see who booked (ignores "show who booked") | own team + own guests | whole site | whole site | yes | yes |
  | Cancel / move others' bookings | own team + guests they host/booked | whole site | whole site | yes | yes |
  | Site bookings list / people list | filtered to team | whole site | whole site | yes | yes |
  | Statistics | team: attendance per member | site overview (dashboard), no names (ADR-055) | site overview + attendance per person/team | yes | yes |
  | Manage teams (members of Group Managers) | – | – | yes | yes | yes |
  | Locations (buildings, floors, areas, desks, floor plans) | – | – | – | yes | yes |
  | Policy, site settings, booking access, roles | – | – | – | yes | yes |

  - **Site Manager redefined:** location administration moves to **Site Admin only**. Existing Site Manager assignments
    (users and AD groups) keep the role name and lose location editing; they gain attendance statistics and team
    management. No data migration of assignments is needed – only the authorization rules change (`CanManageSite`
    splits into booking-management vs. location-administration checks).
  - **Power User** = Site Manager without attendance per person and without team management.
  - **Group Manager / teams:** a team belongs to one Group Manager on one site. Members are single users and/or AD groups
    (group members resolved through the directory – only users who signed in once count). Assigned by Site Admins,
    Site Managers of the site and Global Admins. **A user may belong to several teams on the same site** (e.g. line
    manager + project lead); this must be clearly visible – a "member of n teams" marker with the team names wherever
    team members are listed (team page, people list, Group Manager's statistics) and in the user's detail. Each Group
    Manager counts the person in their own statistics; site-level totals count a person once.
  - **Names for Group Managers:** only their team members and the guests they host/booked; other bookings follow the
    site's "show who booked" setting (ADR-036).
  - **Attendance** = booked days (no check-in yet), counted on the site's open days (policy, ADR-052); cancelled
    bookings do not count. Shown per month and per period.
  - **Export** (monthly report as PDF and CSV) is a separate task (T29) – scope and per-role permissions (Power User,
    Group Manager, Site Manager, Site Admin, Global Admin) to be agreed with the owner first.
- **Answered by the owner 2026-12-01 (T27):** (1) Group Manager is a **team ownership, not a site role** – it combines
  with Power User / Site Manager / Site Admin on the same site (the broadest right wins). (2) A Group Manager **may book
  for team members without booking access** to the site, like the other managers (who book for any active user); the
  team page and the Group Manager's People list mark such members ("No booking access"). (3) One person may own
  **several teams** on a site; **each team has exactly one Group Manager** (deputies possibly later).
- **Consequences:** new tables for teams/team members (audited), new role values in `user_role_assignments`, new claims
  and `IAccessScope` members (team member ids per site), `BookedByVisibility` and the booking service gain a team check.
  ARCHITECTURE/SECURITY role sections and REQUIREMENTS are updated in T26.
- **Implementation (T26, 2026-12-01):** `AppRole.PowerUser = 4` (migration `PowerUserRole` widens the role scope checks),
  claim `ob:power_user_site`, `IAccessScope.PowerUserSiteIds`. `CanManageSite`/`WhereManageable` were removed and every
  caller moved to `CanManageBookings`/`WhereBookingsManageable` (bookings, lists, dashboard, booking user lookup, names,
  site reach) or `CanAdministerLocations`/`WhereAdministrable` (location, floor plan and equipment services). The whole
  `/Admin/Sites` folder now requires `RequireSiteOrGlobalAdmin`. Several site roles on one site (through AD groups) →
  the highest wins (Site Admin > Site Manager > Power User). Admin start page/menu: new group "Bookings" (Site bookings,
  Dashboard – Power User and up); "Locations" is Site Admin and up. Until T27/T28 Site Manager and Power User have the
  same rights.
- **Implementation (T27, 2026-12-01):** tables `teams` / `team_members` (migration `Teams`, audited; members are users or
  AD groups by **name** like `site_access_grants` and `role_group_mappings`, not by SID). `ITeamMembership` resolves
  members (direct + AD group members via the directory, active users who signed in once); the Group Manager's members per
  site are resolved at sign-in with the roles (`UserAccess.TeamMemberIds`) and carried as claims `ob:team_site` /
  `ob:team_member` (role claim `GroupManager`); team changes invalidate the manager's cache entry, AD membership changes
  apply after the cache period. `IAccessScope`: `IsGroupManager`, `IsTeamMember`, `CanManageBookingsOf(site, user)`,
  `CanBookForOthers`, `CanBookFor(site, actor, user)`, `CanManageTeams` (Site Manager + Site Admin + Global Admin).
  `BookingAccess.RoleFor` → Manager for team members' bookings only (the Group Manager's own bookings stay owner bookings,
  cutoff applies); `BookedByVisibility.CanSeeName`/`ShowsHost` per booking. A Group Manager reaches the site (like the
  site roles) and is not limited by an own grant's last day. Lists: Site bookings = team members' bookings + guests the
  Group Manager hosts; People = team members (also without own access); the booking dialog's person picker offers team
  members only. Pages `/Admin/Teams` (site list, create) and `/Admin/Teams/{id}` (members, rename, change manager,
  delete; Group Manager read-only). "Member of n teams" marker (`_TeamMarker`) on the team page, People list (all
  managers) and user details (Teams card, also "Group manager of"). Dashboard stays Power User and up (team statistics
  T28). `AdminLevel.GroupManager` is the lowest admin level (Admin menu: Site bookings, Teams).

## ADR-054 – Attendance statistics for teams and sites (T28)
- **Date:** 2026-12-01 · **Status:** Accepted (follows ADR-053; details chosen in T28 – to confirm with the owner)
- **Context:** ADR-053 gives Group Managers attendance per team member and Site Managers / Site Admins / Global Admins
  attendance per person and team for the whole site; Power Users get the dashboard only. Attendance = booked days on
  the site's open days, per month and per period.
- **Decision:**
  - **Page** `/Admin/Attendance?site=&team=&from=&to=` ("Attendance" in the admin menu's Bookings group, also linked
    from the team page). One site at a time (default: home site if allowed, else the first active one). Default period:
    the current month and the two before it, as whole months (so the current month includes days after today – they
    count the bookings made so far, the page says so); shortcuts this/last month, last 3/6/12 months; max 366 days.
  - **Booked day** = a site-local open day (policy: weekends only with `AllowWeekends`, like ADR-052) on which the person
    has an own, not cancelled booking on the site **starting** that day; several bookings on one day count once. Guest
    bookings do not count for their host. Bookings on other sites never count.
  - **Who is listed:** site-wide viewers without a team filter see everyone with at least one booked day **plus** every
    member of the site's teams (so members without bookings show up with 0); people who can book but did not and are
    in no team are not listed (a site may grant access to large AD groups). With a team filter, and for Group Managers,
    the team members only (direct + AD group members who signed in once, active users). Each person once.
  - **Figures:** per person booked days per month and in total and % of the open days; per team members, booked days
    per person, % (booked days / (members × open days)) and % per month (trend); totals over the listed people count a
    person in several teams **once**, while every team counts them in its own row. "Few" = fewer than 20 % of the open
    days (about less than one day a week), "None" = no booked day; both are listed separately ("Few or no booked days").
  - **Several teams:** the "member of n teams" marker with all team names of the site, as on the team page.
  - **Authorization:** `IAccessScope.CanSeeSiteAttendance` (= `CanManageTeams`) for the whole site; otherwise a Group
    Manager of the site sees only the teams they own (a foreign team id → 403, unknown → 404); Power Users and regular
    users → 403; site read from the DB. AD groups the directory cannot answer are named in a warning.
  - **Implementation:** `Admin/Attendance/AttendanceQueries` loads a narrow projection of the period's bookings and
    counts in memory with the site's DST-correct day boundaries (like ADR-052); team members are resolved with
    `ITeamMembership` on every call. No migration, no chart (tables only, the monthly row is the trend).
- **Consequences:** no check-in yet, so attendance means *booked* days. Large sites with many AD group members resolve
  the groups on every page load (measure in T25). Export (PDF/CSV) is T29.

## ADR-055 – Monthly report: printable page and CSV (T29)
- **Date:** 2026-12-01 · **Status:** Accepted (scope decided by the product owner; revised the same day)
- **Context:** ADR-053 left the export of a monthly report (PDF + CSV) open: contents per role, PDF library, delivery
  (download or scheduled e-mail) and personal data in the files.
- **Owner decisions (2026-12-01):** (1) the report **follows the rights of the pages** it summarises; (2) **no automatic
  sending of data** – the later scheduled e-mail (T30) contains a **link** to the report, opening it is logged and counts
  as a download; (3) files hold **display name + username** (`DOMAIN
ame`); (4) **Power Users see no names in
  statistics** – only site-wide figures (dashboard and report); they keep names where they book for others.
  **Revision:** a first version rendered the PDF on the server with PDFsharp/MigraDoc. Its MIT licence ends at 6.2.x
  (6.5+ is AGPL), so the owner chose to drop the library: the browser prints the report page / saves it as PDF.
- **Decision:**
  - **Report** = one calendar month of one site (site-local days). Picker `/Admin/Reports?site=&month=yyyy-MM` ("Monthly
    report" in the admin menu's Bookings group, Power User and up plus Group Managers; linked from the dashboard and
    attendance pages with the last complete month of their period). Default month: the last complete month. Months
    more than five years away are refused (Invalid).
  - **Report page** `/Admin/Reports/View?site=&month=` – server-rendered tables with a print stylesheet (A4, no app
    header/footer/banner, repeating table headers) and a "Print / Save as PDF" button (`data-ob-print`, `site.js`;
    without JavaScript the browser's print command works the same). This is the URL the e-mail will link to.
  - **Parts per role:** *Overview* (the T21 dashboard figures: KPIs, utilization per floor, most used desks, occupancy
    per day) when `CanManageBookings`. *Most active users* (names) only with `CanSeeSiteAttendance` on every covered
    site (`DashboardReport.UsersVisible`) – also on the dashboard page. *Attendance* (T28: summary, teams, people) for
    the whole site when `CanSeeSiteAttendance`, or the Group Manager's own teams. So a Power User gets figures without
    any name, a Group Manager without a site role the attendance of their teams only. The parts are built with
    `IDashboardQueries` / `IAttendanceQueries`, so their scope checks apply unchanged. No team filter.
  - **CSV:** **attendance** (one row per person: site, month, name, username, active, teams, booked days, open days,
    percent, level) and **overview** (one row per day). A CSV whose part the viewer lacks → 403. UTF-8 with BOM, `;`
    separator, CRLF (opens directly in Excel with a Swedish locale), cells starting with `= + - @` (or tab/CR) are
    prefixed with `'` (CSV injection). Downloads are POST forms (antiforgery).
  - **Audit:** opening the report page → `ReportViewed`, a CSV download → `ReportExported`; entity type `Report`, entity
    id = site id, new values `Format` (`Page`/`AttendanceCsv`/`OverviewCsv`), `Month`, `Overview`, `Attendance`
    (`Site`/`OwnTeams`/null), `People`. Written directly (not an entity change); refused requests write none.
  - **Personal data:** the picker warns (when the report has names), the report says "Contains personal data".
  - **Code:** `Application/Admin/Reports` – `IMonthlyReportService` (`ListSitesAsync`, `BuildAsync`, `ViewAsync`,
    `ExportAsync` → `ReportFile`), `MonthlyReportCsv`; pages `Admin/Reports/Index` + `View`. No PDF library.
- **E-mail (T30):** the job sends only a link to `/Admin/Reports/View` (site, month) – no data, no attachment. The rights
  are checked with Windows authentication when the link is opened, with the recipient's *current* roles, and the view is
  audited. Recipients need network access to the app.
- **Consequences:** no migration, no new package. Print layout depends a little on the browser (its own header/footer
  with page numbers). The audit viewer lists `Report` as entity type; the entry's label is the site name.

## ADR-056 – Monthly report e-mail: opt-in, link only, first open day (T30)
- **Date:** 2026-12-01 · **Status:** Accepted (owner decisions 2026-12-01)
- **Context:** ADR-055 decided that the scheduled e-mail of the monthly report carries only a link. Open: SMTP settings,
  recipients, schedule and the shape of the e-mail.
- **Owner decisions (2026-12-01):** (1) SMTP in the **configuration** (section `Smtp`; password in a secret store or
  environment variable, never in the database); (2) recipients **opt in per site** themselves; (3) sent on the **first
  open day** of the month at 07:00 site time, for the month before; (4) **one e-mail per recipient** with a link per
  subscribed site.
- **Decision:**
  - **Opt-in** on the Monthly report page (`/Admin/Reports`, card "Monthly e-mail", handler `Mail`): ticks for the
    active sites the user may open a report for (`IReportSubscriptionService`); a site outside that list → 403. Shows the
    address from the directory, warns when there is none, and says when the server does not send e-mail. Table
    `report_subscriptions` (audited; unsubscribe = delete).
  - **Schedule:** first open day = Monday–Friday, every day when the site's effective policy allows weekends (same rule
    as attendance, ADR-054); `ReportMail:SendTime` (default 07:00) in the site's time zone; a non-existent local time
    moves forward. Sent only within `CatchUpWindow` (default 2 days) after that instant – downtime is caught up, a new
    subscriber does not get last month's link in the middle of the month.
  - **Job:** `ReportMailJob` checks every `Interval` (default 15 min). Per recipient: deactivated or no e-mail address →
    the links are recorded as `Skipped`; rights resolved like at sign-in (assignments + AD groups + teams); sites they may
    no longer open → `Skipped` (Warning); the rest in one e-mail. SMTP failure → `Failed`, retried after `RetryDelay`
    (30 min) up to `MaxAttempts` (5; giving up logs an Error). Directory unavailable → nothing recorded, next run tries
    again. `report_mail_deliveries` (unique user + site + month) keeps a link from being sent twice. Run the job on
    **one server** only.
  - **E-mail:** English like the UI, plain text + HTML (names HTML-encoded), subject "Monthly desk booking report –
    {month}", one link per site to `{ReportMail:BaseUrl}Admin/Reports/View?site=&month=yyyy-MM` (the base URL comes from
    configuration, never from a request), a note that opening is audited, and where to switch it off. No figures, no
    names of others, no attachment.
  - **Library:** MailKit 4.18.2 (MIT; 5.0 was three weeks old). Certificate validation stays on (machine trust store).
  - **Configuration:** `ReportMail:Enabled` (default false), `BaseUrl`, `SendTime`, `CatchUpWindow`, `MaxAttempts`,
    `RetryDelay`, `InitialDelay`, `Interval`; `Smtp:Host`, `Port`, `Security` (`Auto`/`None`/`StartTls`/`SslOnConnect`),
    `Username`, `Password`, `FromAddress`, `FromName`, `Timeout`. When enabled, a missing or invalid setting stops the
    start-up with all problems listed. See `docs/DEPLOYMENT.md`.
  - **Server file (owner, 2026-12-01):** the repository may become public, so no real SMTP details are needed or stored;
    the setup is documented instead. On a server the settings go in the optional `appsettings.Email.json` next to
    `appsettings.Server.json` (loaded by `ServerSettings` after it; the installer rewrites the server file and never
    touches this one); `deploy/appsettings.Email.example.json` (placeholders) ships in the package. Secrets may also be
    app pool environment variables (`Smtp__Password`).
  - **Test e-mail (owner, 2026-12-01, T30b):** Global Admins see the SMTP status (server, sender, report e-mail on/off,
    configuration problems – never the user name or password) on **System settings** and can **send a test e-mail** to
    their own directory address (`IEmailTestService`; `IEmailSender.GetStatus()`). The message holds no data; the SMTP
    error is shown to the admin and logged as a Warning. It works while `ReportMail:Enabled` is off.
- **Consequences:** migration `ReportMail` (two tables). Subscriptions of users who lost their rights stay but send
  nothing. `report_mail_deliveries` grows by one row per subscriber, site and month (small; no retention yet).

## ADR-057 – HTTP hardening: strict CSP, security headers, Secure antiforgery cookie (T22)

**Context.** T22 hardens the HTTP layer. Most views already used script files; a few rendered server-computed layout
values as inline `style` attributes (floor plan markers/areas, meter widths, style guide swatches). The antiforgery
cookie had no `Secure` flag (found in T17c).

**Decision.**
- `SecurityHeaders.UseSecurityHeaders()` adds to **every** response (in `OnStarting`, so error/status pages too; a header
  an endpoint set itself wins – floor plan images keep `default-src 'none'; sandbox`):
  `Content-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self';
  connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'`,
  `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY` (antiforgery's own `SAMEORIGIN` suppressed),
  `Referrer-Policy: strict-origin-when-cross-origin`, `Permissions-Policy` (camera, microphone, geolocation, payment,
  USB, … off; fullscreen self), `Cross-Origin-Opener-Policy` and `Cross-Origin-Resource-Policy: same-origin`.
- **No `unsafe-inline` at all.** Inline `style` attributes became `data-ob-style="left: 25%; …"`, applied by `site.js`
  through the CSSOM (allowed by CSP) before the page scripts run; only layout properties and `--ob-*` custom properties
  are accepted. Without JavaScript markers are unpositioned – the desk grid below the plan stays the full fallback.
  JSON data blocks (`<script type="application/json">`) are not executed and need no exception. A test scans all views
  for inline scripts, `style` attributes/elements and `on*=` handlers.
- `data:` images only for Bootstrap's CSS icons. No nonces needed today.
- HSTS (outside Development): max-age 365 days, **no** `includeSubDomains`/`preload` – other intranet hosts under the same
  domain may still use HTTP.
- Antiforgery cookie: `Secure` always (Development: same as request, for the plain-HTTP launch profile), `HttpOnly`,
  `SameSite=Strict`. Antiforgery then refuses plain-HTTP requests – fine for IIS (HTTPS only) and the demo tunnel
  (forwarded HTTPS scheme). Integration tests now call the app over `https://localhost`.
- No `Server` header: Kestrel `AddServerHeader=false`; IIS via the app's `web.config` (`removeServerHeader="true"`,
  `<remove name="X-Powered-By" />`) – `dotnet publish` merges the ASP.NET Core handler into it.
- Dependency scan 2026-12-01: `dotnet list package --vulnerable --include-transitive` → none; `npm audit` of the
  vendored front-end versions → none. Available updates are .NET 11 majors only (not taken).

**Consequences.** New views must not use inline scripts/styles (the test fails); dynamic positions go through
`data-ob-style` or CSSOM in a script file. `dotnet watch` hot reload (websocket) is blocked by `connect-src 'self'` –
use `dotnet run`. Verify the IIS headers on the lab at the next deployment (T24).

## ADR-058 – E2E test suite: Playwright for .NET against Kestrel in the test process (T23)

**Context.** T23 adds real browser tests for the main flows. Integration tests use `TestServer`, which a browser cannot
reach; the app needs HTTPS outside Development (Secure antiforgery cookie, ADR-057).

**Decision.**
- New project `tests/OfficeBooking.E2E.Tests` (xUnit, `Microsoft.Playwright` 1.65.1, Apache-2.0). Fixture
  `E2EAppFactory` = `WebApplicationFactory<Program>` with .NET 10's `UseKestrel` + `StartServer`: the real app on a random
  loopback port with a **self-signed certificate created per run** (no dependency on the dev certificate; the browser
  ignores certificate errors), `Testing` environment, own Testcontainers PostgreSQL, migrate + seed like the integration
  fixture. `UseStaticWebAssets()` is required – outside Development `MapStaticAssets` only knows published files, so
  CSS/JS would be 404 in the build output.
- Users per browser context through the DevImpersonation **header** (`ExtraHTTPHeaders`), seeded `DOMAIN\test.*`
  accounts or `TestData.AddUser` (file linked from the integration tests – one source of fictional data).
- Browser: the **installed Edge** (`msedge` channel) on Windows by default – no browser download; elsewhere Playwright's
  Chromium. Override with `E2E_BROWSER_CHANNEL`, `E2E_HEADED=1`, `E2E_SLOWMO`.
- Every test fails on browser console errors, uncaught script errors and failed sub-resources (CSS/JS/fetch ≥ 400);
  an intended error status of the page itself is passed explicitly (`AssertNoConsoleErrors(403)`).
- Selectors: `data-testid` and form ids, not CSS layout classes (toasts by their `ob-toast-*` class).
- Part of plain `dotnet test` (`Category=E2E`, ~20 s); filter `Category!=E2E` to skip.

**Consequences.** UI changes that break a covered flow fail `dotnet test`. Keep `data-testid` attributes stable. The
E2E suite covers the main journeys only; rules and edge cases stay in integration tests.

## ADR-059 – IIS deployment package, first-run reference data, gMSA option (T24)

**Context.** T24 completes the production installation started in T08b (ADR-028): a publish profile, database setup,
a full guide, and the reference data a fresh production database needs. The dev seed only runs in Development/Testing.

**Decision.**
- **Reference data** (`ReferenceDataJob` + `ReferenceDataSeeder`, Infrastructure): in **every** environment, a hosted
  service creates the global default booking policy with the built-in defaults when no global row exists. Runs in the
  background, so an unreachable database never delays or fails the start-up (Warning, retry every minute, at most 10
  attempts; `Database:EnsureReferenceData`, `ReferenceDataRetryDelay`, `ReferenceDataMaxAttempts`). Inserted through the
  tracked DbContext → stamped and audited as `system`. Idempotent; concurrent starts on several servers are safe via the
  unique index (NULLS NOT DISTINCT) – the losing insert's `UniqueConstraintViolationException` is ignored. Only the
  DML-only app account is needed. Not in a migration: migrations stay schema-only and the row gets a normal audit entry.
  Default `app_settings` rows are not created (defaults in code, ADR-051).
- **Publish profile** `Properties/PublishProfiles/IIS.pubxml` (Release, win-x64, framework-dependent, in-process),
  used by `New-OfficeBookingPackage.ps1`; `AspNetCoreHostingModel=InProcess` also in the project.
- **`web.config`** stays limited to headers; Windows/anonymous authentication is set per site by the installer in
  `applicationHost.config` (sections locked at server level → 500.19 in `web.config`). The TODO's "anonymous off" is
  superseded by ADR-028: anonymous stays **on** for `/health` and error-page assets; the app's fallback policy protects
  everything else.
- **gMSA option**: `Install-OfficeBooking.ps1 -AppPoolIdentity 'DOMAIN\name$'` runs the app pool as a group Managed
  Service Account (checked with `Test-ADServiceAccount` when the AD module exists), sets
  `windowsAuthentication/useAppPoolCredentials=true` (Kerberos with the SPN on the gMSA; false for
  ApplicationPoolIdentity), grants the folder ACLs to that identity and removes the previous identity's access.
- **Database setup script** `deploy/New-OfficeBookingDatabase.sql` (psql): owner role (DDL, migrations only), DML-only
  app role, database, `PUBLIC` revoked on database and schema, default privileges for tables/sequences/functions created
  by the owner; passwords via `\password` (client-side encrypted, not logged). Shipped in the package.
- **Data Protection keys** stay in the app pool profile (DPAPI, `loadUserProfile`) – single server only.
- Guide: `docs/DEPLOYMENT.md` (requirements, AD/SPN/gMSA, database, package, install, first run, updates/rollback,
  protecting the configuration, admin recovery, troubleshooting, feature settings).

**Consequences.** A fresh installation has a saved global policy within seconds of the first start; admins only review
it. Running several servers needs a shared Data Protection key store first (follow-up). The gMSA path is implemented
and documented but not yet exercised in the lab (lab uses ApplicationPoolIdentity).

## ADR-060 – Scale check: paged people lists, AD group member cache (T25)

**Context.** T25 checks the app with 5 sites, 2,000 desks, 5,000 users and a year of bookings (~338,000), 355,000 audit
rows and 1,000,000 log rows. Results and method: [PERFORMANCE.md](PERFORMANCE.md).

**Decision.**
- **Scale data set** in a separate database (`scripts/perf-db.ps1`, `scripts/perf/seed-large.sql` – raw SQL, fictional,
  never against the dev or a production database) and a page timer (`scripts/perf/measure.ps1`). The fake directory
  can add matching generated accounts (`Directory:FakeGeneratedUsers`) and simulate a slow group query
  (`Directory:FakeGroupMemberLookupDelay`) – both Fake provider only (Development/Testing).
- **Paging of lists that grow with people:** attendance per-person table 100 per page (`p`) plus the filter "only few or
  no days" (`low=true`); the warning card shows the 10 lowest. Team page people 100 per page. The figures (totals, teams,
  months) are still computed over everyone; paging is presentation only (the report is computed in memory anyway).
  The printable monthly report stays unpaged (it is meant for print / PDF).
- **AD group member cache:** `CachingDirectoryService` decorates every directory provider and caches
  `GetGroupMemberSidsAsync` per server for `Directory:GroupMemberCacheDuration` (default **5 minutes**, 0 = off).
  Concurrent lookups of the same group share one directory call; `null` (unknown group / directory unavailable) is not
  cached. Other directory calls are not cached here (the signed-in user's groups are cached with the user, ADR-024).
- **No new indexes:** every measured query is served by existing indexes or is a retention-bounded scan (logs text
  search, audit user filter, guest anonymisation) under 0.2 s. The year-long all-sites dashboard (0.3 s) keeps its
  portable in-memory aggregation (ADR-052).

**Consequences.** A change of AD group membership reaches the people page, team pages and attendance within 5 minutes
and a Group Manager's rights within 15 minutes (group cache + `Identity:UserCacheDuration`). Several servers each keep
their own cache. Load tests (many concurrent users) and real AD latency remain to be checked in the lab.

## ADR-061 – Branding: custom app name and logo (T31)

**Context.** Owner request 2026-12-02: a Global Admin should be able to replace the "OfficeBooking" text top left with
a company's own name and/or logo without breaking the menu.

**Decision (owner answers in brackets).**
- **Name** (used *everywhere* – owner): header, browser tab title, footer (with "OfficeBooking <version>" kept on the
  right), printed monthly report, e-mail subjects and closing line, and the SMTP sender name when `Smtp:FromName` is
  empty (new default; an explicit `FromName` still wins). Max **30 characters, 20 recommended** (owner); the form shows
  both limits and a live counter `n / 30`, highlighted above 20. Whitespace is trimmed/collapsed, control characters are
  rejected, empty = "OfficeBooking". Stored in `app_settings` (`Branding:Name`, `Branding:ShowNameWithLogo`).
- **Logo**: PNG, JPEG or WebP, max 512 KB, 16–4000 px, type detected from the bytes (shared `ImageFormatDetector`).
  **No SVG** (script/XSS risk; sanitising is not worth it for a header logo) – the error message says so. No server-side
  resizing (no image library): CSS scales it to max 40 × 180 px (36 × 140 on small screens), proportions kept; the
  `width`/`height` attributes reserve the space. Stored in the database (`brand_logos`, single row) – not in `wwwroot`,
  which a redeploy overwrites and which is per server. The bytes are not audited; an audited `Branding:Logo` row
  describes each upload (hash, type, size, file name) and is deleted with the logo.
- **Modes**: name only (default), logo + name, logo only ("Show the name next to the logo"). With a logo the default
  grid mark is not shown; in logo-only mode the name is the logo's `alt` text.
- **Serving**: `GET /branding/logo?v=<first 16 hex of the SHA-256>`, **anonymous** (the header is also on the 401/403
  pages; a logo is not sensitive), `nosniff`, `default-src 'none'; sandbox`, `public, max-age=1 year, immutable` for the
  current version, `no-cache` otherwise.
- **Caching**: `BrandingProvider` (singleton) caches 1 minute and is cleared on change → immediate on this server,
  within a minute on others. If the database cannot be read the default branding is shown (logged as Warning).
- **Header layout**: the brand gives way first: the name gets "…", and when only a stub would fit (< 64 px) `site.js`
  hides it (full name in the link's `title`); the logo keeps its size (`--ob-brand-min`). Menu items stay on one line
  at ≥ 992 px; only if the row would still overflow does the header get `.is-tight` and the items wrap (previous
  behaviour). The live preview on the settings page reads a chosen file as a `data:` URL (allowed by `img-src`).
- **Favicon**: not changed (owner: later).

**Consequences.** Migration `Branding` (table `brand_logos`). Existing `Smtp:FromName` settings keep working; new
installs send as the app name. In Development the environment badge takes room: at 992–1100 px the default name may be
hidden next to the mark (production has no badge).

## ADR-062 – Multi-day picker as a calendar; status never shown by colour alone (T32)

**Context.** Owner 2026-12-02: "Book more than one day" (T17p) laid the days out as wrapping buttons – in the 500 px
dialog Mon–Thu landed on one row and Friday on the next. Two mock-ups were shown (week rows, month calendar); the owner
chose the month calendar and asked for clearer markings for colour-blind users ("B2").

**Decision.**
- **Calendar grid**: fixed weekday columns (Mo–Fr, plus Sa/Su only when the window contains a weekend day, i.e. the
  policy allows weekends), one row per ISO week with its number, from the week of the first bookable day to the week of
  the last. Days outside the window are faded placeholders so every day stays under its weekday; the 1st of a month
  shows the month ("1 Jan"); the title names the month(s).
- **Never colour alone**: each status has an icon *and* a cell style besides its colour – booked: `person-fill-x`,
  hatched, orange border; already yours: `person-fill-check`, tinted; closed: `lock-fill`, dashed grey; another desk of
  the user's that day: `person` outline; selected: filled + white check. A legend lists the statuses shown. Each day
  has a visually hidden full label ("Thu 3 Dec – Booked"); the existing colours (`--ob-desk-*`) are unchanged.
- **One layout model**: `DeskDayCalendar.Build(DeskDays)` (Web/Ui) computes the grid, texts, icons and legend. The
  server partial `_DeskDays` renders it; `?handler=DeskDays` now returns it as JSON (camelCase, enums as strings) and
  `booking.js` renders the same markup – no layout logic in JavaScript.

**Consequences.** The JSON of `?handler=DeskDays` changed shape (internal, only `booking.js` uses it). No schema or
rule change – which days can be picked is still decided by `GetDeskDaysAsync` and the booking service.

## ADR-063 – Public holidays and site closure days (T33, T34)
- **Date:** 2026-12-02 · **Status:** Accepted (T33 implemented 2026-12-02; T34 implemented 2026-12-03)
- **Context:** The app has no notion of public holidays – a day is only "Closed" by policy (weekends, booking window)
  or the end of a site-access grant. The app will be used in several countries, whose public holidays differ (also per
  region, e.g. German federal states), and movable holidays (Easter, Ascension, Midsummer) change every year.
- **Owner answers 2026-12-02:**
  1. A holiday **warns, it does not block**: the day is shown greyed like a closed day (T32 style) with the holiday's
     name, but can still be booked after a confirmation ("Christmas Eve – the office is normally closed").
  2. **Existing bookings** on a day that becomes a holiday later are **flagged for admins** (not cancelled, users not
     notified) – for now.
  3. **Whole days only** (no "closes at 13:00"); some people work the whole day anyway. In Sweden Midsummer Eve,
     Christmas Eve and New Year's Eve are de facto closed and belong in the Swedish calendar although not official
     public holidays.
  4. Start with **Europe: Sweden and Germany**.
  5. Responsibility: **Global Admin** manages holiday calendars; **Site Admin** handles the site's details.
- **Owner answers when T33 started (2026-12-02):** Germany = **one calendar per federal state** (national holidays +
  the state's), plus "Germany (national holidays only)"; generated names in **English**; in the multi-day picker a
  holiday is **selectable but needs a confirmation** (never picked in bulk); the reminder is shown on the admin pages
  **and** sent by e-mail.
- **Decision (T33):**
  - **Data** (migration `Holidays`): `holiday_calendars` (name unique, optional `rule_set` key), `holidays` (calendar +
    date unique, name), `sites.holiday_calendar_id` (FK, restrict), `site_holiday_opt_outs` (site + date: holiday
    switched off for the site, keyed by date so it survives a regenerated year), `site_closure_days` (site + date unique,
    name). All audited (opt-outs/closures with their site). Whole days only; dates are site-local calendar dates.
  - **Built-in rules** (`Domain/Holidays/HolidayRules`, pure): `SE` – official holidays incl. the weekend ones plus the de
    facto closed Midsummer Eve, Christmas Eve, New Year's Eve; `DE` – the 9 national holidays; `DE-xx` – national + the
    state's (Epiphany, Women's Day BE ≥ 2019 / MV ≥ 2023, Easter/Whit Sunday BB, Corpus Christi, Assumption BY/SL,
    Children's Day TH ≥ 2019, Reformation Day, All Saints', Repentance Day SN; Reformation Day 2017 everywhere; Berlin's
    one-off Liberation Day 2020/2025). Bavaria's Assumption Day only applies in Catholic-majority municipalities – a site
    elsewhere switches it off. German Christmas Eve/New Year's Eve are not legal holidays and are not generated (add
    them to the calendar or as closure days if wanted). Years 2000–2100.
  - **Global Admin** (`/Admin/Holidays`, `HolidayCalendarAdminService`): create (with rules: current year, from 1 October
    also next year, generated at once), rename, delete only when no site links it, generate a year, import iCal/CSV
    (`HolidayImportParser`: all-day `VEVENT`s, multi-day events expanded, `RRULE` skipped; CSV `YYYY-MM-DD,name`; max
    256 KB), add/remove single entries. Generating and importing only **add missing dates** – edited entries are kept.
  - **Site Admin** (`/Admin/Sites/{id}/Holidays`, `SiteHolidayAdminService`, `CanAdministerSite`): pick the calendar,
    switch single holidays off/on, add/remove closure days (a closure day's name wins over the calendar's).
  - **Booking**: `ISiteHolidays` gives the names per date. Grid/plan: banner + name in the summary, plan and grid toned
    down; day arrows get a flag and the name in the tooltip; multi-day calendar: own cell kind `holiday` (`bi-flag-fill`,
    solid grey cell) that stays selectable but "Select all free days" skips it. `BookingService` returns
    `HolidayNotConfirmed` unless `ConfirmHoliday` is set (create, and move to another day); the dialog shows a
    "Book anyway" tick that is required only while a picked day is a holiday. Policy "Closed" stays a hard block.
  - **Dashboard / attendance / monthly report**: holidays and closure days are closed days (not in the open-day count).
  - **Reminder**: from 1 October, calendars used by an active site without entries for next year (the current year
    always) are listed for Global Admins on the Administration and Public holidays pages. E-mail: **opt-in per Global
    Admin** on the Public holidays page (like the report e-mail – there is no list of Global Admins, they come from AD
    groups), one e-mail per missing year, sent by the report e-mail job (`ReportMail:Enabled`, same SMTP), right
    re-checked at send time, retries like ADR-056 (`holiday_reminder_deliveries`).
- **Owner answers when T34 started (2026-12-03):** flag **only bookings nobody confirmed** (not those made with
  "Book anyway"), and administrators can **keep** a flagged booking so it leaves the list without being cancelled.
- **Decision (T34):**
  - `bookings.holiday_confirmed` (migration `BookingHolidayConfirmed`, default false): set when a booking is made or
    moved to another day on a holiday with the confirmation; cleared when moved to an ordinary day; unchanged by a move
    within the same day. Existing rows start unconfirmed – bookings confirmed under T33 show up once and can be kept.
  - `IHolidayBookingFlags` computes the flags on the fly (no stored "new holiday" event): active, not ended, unconfirmed
    bookings whose site-local start day is a holiday/closure day of the site *now* – so adding a closure day, generating
    or importing a year, linking a calendar or switching a holiday back on all count. A day that passed or a booking
    cancelled/moved/kept disappears by itself. The query only looks as far ahead as unconfirmed bookings go.
  - **Who sees the notice:** Site Admins of the site and Global Admins (`WhereAdministrable`) – on Administration, the
    site's Holidays page and the calendar page (sites following it). Each day links to the site bookings list with the
    new filter "Only unconfirmed on holidays" (`holiday=true`).
  - **Who keeps:** everyone who may cancel/move the booking as a manager (`CanManageBookingsOf`, also Site Managers,
    Power Users, Group Managers for their teams) – the list where the button sits is theirs too; the booker cannot keep
    it themselves. Keep needs the row version, refuses an ordinary day and a cancelled/ended booking; audited (tracked
    change of the booking). The booking list shows a holiday chip on every holiday booking and "Not confirmed" + Keep
    on flagged ones. Still no automatic cancellation and no notification of the booker.

## ADR-064 – Automatic server updates from GitHub Releases (T35)
- **Date:** 2026-12-03 · **Status:** Accepted (T35a–c implemented and verified in the lab (T35d) 2026-12-03; T35e
  implemented 2026-12-03)
- **Context:** Updating a server meant building a package on a developer machine, copying it to the server, taking a
  database backup by hand, running the installer and checking the result (DEPLOYMENT.md §7). The owner wants updates to
  need as little hands-on work by a server admin as possible, for every organization that runs the app.
- **Decision:**
  - **Releases (T35a).** A tag `vX.Y.Z` (or `vX.Y.Z-rc.N` = pre-release) on a commit in `main` runs
    `.github/workflows/release.yml`: the CI workflow (build + all tests incl. E2E with Playwright Chromium, Linux runner
    because Testcontainers needs Docker), then on Windows `New-OfficeBookingPackage.ps1 -Version X.Y.Z`, and a GitHub
    Release with `OfficeBooking-X.Y.Z.zip`, `OfficeBooking-X.Y.Z.zip.sha256` (sha256sum format) and a build provenance
    attestation (`gh attestation verify`). Tags on commits outside `main` are refused. Actions are pinned to commit SHAs.
  - **Version.** Semantic versioning; the major number goes up when an update needs the admin (new required setting,
    manual step, breaking change). `version.txt` (`version=`, `commit=`, `built=`) lies in the package root and in
    `app\`, so `<InstallRoot>\app\version.txt` is the installed version. The assembly informational version is
    `X.Y.Z+<commit>`. Local builds without a tag are `0.0.0-dev` (older than every release).
  - **Updater (T35b)** `Update-OfficeBooking.ps1` on the server (Windows PowerShell 5.1, administrator/SYSTEM). Set up
    once with `-Configure`: non-secret parameters in `<InstallRoot>\updater\updater.json`; the **migration (DDL)
    password stored encrypted with DPAPI** (machine scope) in that folder, which only administrators and SYSTEM can read
    (not the app pool) – an unattended update has to run the migrations, so the password cannot be asked for each time.
    A run: latest release (or `-PackagePath` zip for servers without internet) → download + SHA256 check → stop the app
    pool → `pg_dump -Fc` backup with the migration role (app stopped = consistent, nothing is lost by a restore) →
    snapshot of `app\` → the **new** package's installer (`-NonInteractive`) → health check. On failure: restore the
    database (drop + recreate schema `public` and restore the dump in **one** transaction) and the previous `app\`,
    start, check health, report. After a successful update the updater replaces itself with the package's copy. Log file
    per run, Windows event log entries, `state.json` with the last result. The installer reuses the existing
    certificate binding when no thumbprint is given, keeps an existing gMSA app pool identity when `-AppPoolIdentity`
    is not given (`ApplicationPoolIdentity` switches back) and keeps a configured log path – before T35b a plain re-run
    switched a gMSA back to ApplicationPoolIdentity and reset the log path. The database is restored only when the
    migration history changed (or the migration bundle failed), so a failed start keeps its log entries. The release
    repository comes from `repository=` in `version.txt` (written by the package script) – nothing is hard-coded.
  - **Unattended updates (T35c).** A scheduled task (SYSTEM, daily maintenance time) runs the updater; by default it
    installs **minor and patch** releases automatically, a new **major** only when an admin runs the updater by hand;
    pre-releases never automatically. Implemented as `-RegisterSchedule [-At HH:mm] [-AutomaticUpdates
    MinorAndPatch|PatchOnly|CheckOnly]` (task `\OfficeBooking\Updater (<site>)`, SYSTEM, daily, default 03:00, no
    catch-up of a missed run during office hours, at most one instance) and `-UnregisterSchedule`; the task runs the
    updater copy in the protected updater folder with `-Unattended` (never asks; `-Version`/`-Force` refused). Unattended
    runs also skip an installation of unknown version (`0.0.0`, first update by hand) and a release whose update was
    **rolled back** (`state.json` keeps `blockedTarget` until an update succeeds; a newer release is tried) – so a broken
    release does not take the site down every night; after a **failed rollback** nothing is installed unattended. A
    skipped update is logged as event 1004 (Warning); `-Status` shows the task, its next run and a block.
  - **Status in the app (T35e).** `state.json` stays admin-only; the updater additionally writes
    `<InstallRoot>\config\update-status.json` (schema version 1: installed version, policy, schedule time or `null`
    without a task, last run, newest release seen on GitHub with its time and URL, blocked release) after every run and
    every configuration change – written to a temporary file and moved, best effort (never fails an update). The config
    folder already grants the app pool read access by inheritance, so no new ACL is needed. The app reads it on demand
    (`IUpdaterStatusSource`, location `Updater:StatusFile`, default next to the server settings file) and shows it to
    Global Admins on System settings with the running version (assembly informational version; local builds are now
    `0.0.0-dev` via `Directory.Build.props`), "X.Y.Z available" when the newest release is newer (same SemVer ordering
    as the updater), a warning when a scheduled task exists but the file is older than 50 h; non-https release URLs are
    not linked. The app never contacts GitHub itself and cannot trigger anything.
  - **Trust.** Every server with automatic updates installs what is released from this repository → only maintainers
    with 2FA may push tags; protect `v*` tags and `main` (rulesets). SHA256 detects broken or swapped downloads; the
    provenance attestation shows that a zip was built by this repository's workflow.
- **Consequences:** Servers need outbound HTTPS to `api.github.com` / `github.com` (optional proxy setting) or get the
  zip copied by hand; PostgreSQL client tools (`pg_dump`, `pg_restore`, `psql`, same or newer major as the server) on
  the IIS server. Downtime per update = backup + migrations (minutes at the scheduled time). A release that breaks
  without failing the health check is not rolled back automatically – the previous package and backup stay on the
  server for a manual rollback.

---

## ADR-065 – Turning automatic updates off: server ceiling + Global Admin switch (T35f)
- **Date:** 2026-12-03 · **Status:** Accepted (owner 2026-12-03), implemented in T35f
- **Context:** The owner wants automatic updates easy to turn off – by a Global Admin in the app and/or in a
  configuration file; when the file says no, a Global Admin must not be able to turn them on (updates then only by
  running the updater on the server).
- **Decision:** Two settings, the stricter one wins.
  - **Server ceiling** – `AutomaticUpdates` in `<InstallRoot>\updater\updater.json` (administrators/SYSTEM only), set
    with `-Configure` / `-RegisterSchedule`: `MinorAndPatch` | `PatchOnly` | `CheckOnly` | `Off` (new). With
    `CheckOnly`/`Off` nothing is installed unattended. Root of trust as in ADR-025: the server configuration decides.
  - **Global Admin switch** – a database setting on System settings (audited). It can only pause/turn off automatic
    installs within the ceiling, never raise it; when the ceiling forbids them the switch is disabled with a hint to run
    the updater on the server.
  - The SYSTEM updater reads the switch from the database with its migration account before an unattended install. The
    app pool gets no write access to anything the updater acts on, so a compromised app or admin account can only
    stop updates, never trigger one. The app learns the ceiling from the status file the updater writes (T35e).
- **Consequences:** Turning updates off needs no server access; turning them on beyond the ceiling does. A paused
  switch shows up as event 1004 ("paused by a Global Admin") on every scheduled run.
- **Implementation (T35f):** `app_settings` row `Updates:AutomaticInstalls` (`true`/`false`; no row = on; any other value
  = paused, fail closed – same rule in `AutomaticUpdateSetting.Allows` and the updater's `Get-AppSwitchAllows`).
  `IAutomaticUpdateSwitchService` (Global Admin only, row-version conflict check); the ceiling comes from
  `update-status.json`: `MinorAndPatch`/`PatchOnly` with a scheduled task = may be allowed, `CheckOnly`/`Off`/unknown
  values or no task = "Allow" refused (pausing is always possible), no readable file = unknown (switch usable, the
  updater decides). UI: "Pause automatic updates" / "Allow automatic updates" buttons instead of a toggle (works without
  JavaScript, clear what a click does). The updater reads the switch only when the policy would install (one query with
  the migration account); a read error fails the run before any change. `Off` (new) differs from `CheckOnly`: the
  scheduled run does not contact GitHub at all (event 1005).

---

## ADR-066 – Ending the lingering worker process after the app has shut down (T35g)
- **Date:** 2026-12-03 · **Status:** Accepted
- **Context:** In the lab every scripted app pool stop took the full `shutdownTimeLimit` (90 s, WAS events 5013/5138
  "failed to stop a listener channel for protocol 'http'") although the ASP.NET Core Module logged "Application ... has
  shutdown" (event 1033) after about 1 s. Reproduced: one idle HTTP keep-alive connection to the site (left open by
  `Invoke-WebRequest` in the same PowerShell process – the installer's health check runs inside the updater, which then
  stops the pool again on a rollback – or by a browser or the demo tunnel) keeps IIS from ending `w3wp.exe`; with the
  connection closed the stop takes ~2.5 s. Idle-timeout shutdowns were never slow (no clients). Not caused by the app
  (hosted services, sinks): the managed side has finished when 1033 is written. Also found: reading the pool's
  `IIS:\AppPools\<pool>` item while it is stopping blocks until the worker process has exited.
- **Decision:** The updater (`Stop-AppPoolAndWait`) and the installer note the pool's `w3wp.exe` ids (by `-ap "<pool>"`
  on the command line) before `Stop-WebAppPool`; once event 1033 for the site's root app (`/APPHOST/<SITE>'`) is at least
  2 s old and a noted process still runs, it is ended (`Stop-Process -Force`). Without that event they wait
  `shutdownTimeLimit + 30 s` as before. `shutdownTimeLimit` is read before the stop. Health checks use
  `-DisableKeepAlive`. IIS settings stay unchanged (lowering `shutdownTimeLimit` would also cut short real requests on a
  recycle; ordinary recycles overlap and cause no downtime anyway).
- **Consequences:** A pool stop takes ~3–4 s instead of up to 90 s (verified in the lab: no WAS error events, pool starts
  normally). Only processes of our own pool are ended, and only after the app reported a completed shutdown.

## ADR-067 – Internal penetration test: local targets first, lab in a window, findings kept out of git (T36)
- **Date:** 2026-12-04 · **Status:** Accepted
- **Context:** The owner asked for a penetration test of the service. The lab's IIS server is shared with another
  project, and the PoC test with real test users through the Cloudflare tunnel is still running (T50). The repository
  is public.
- **Decision (owner, 2026-12-04):** Claude carries out the test itself (tools + manual review), plan in
  `docs/PENTEST.md`. Destructive and high-volume tests run only against local targets: a Testing stack with
  impersonation (role matrix) and a Production-configured stack (DML-only DB role, demo login on a test host name).
  The lab gets only non-destructive IIS/TLS/AD/ACL/DB-privilege checks in a time window the owner agrees to. The demo
  login is tested locally; the public tunnel URL only passively. Findings stay in the git-ignored `.local/pentest/`
  until fixed; the committed record is the fix, its regression test and a summary in PENTEST.md §9.
- **Consequences:** The PoC users and the other project are not disturbed outside the agreed window. IIS- and
  AD-specific behaviour is covered by spot checks only. An external test before a production rollout is still
  possible later with the same plan as its scope document.

## ADR-068 – Pentest targets reach the database through a Unix socket relay (T36b1)
- **Date:** 2026-12-05 · **Status:** Accepted
- **Context:** Pages on the local pentest targets took 1–15 s and parallel load hit Npgsql's connect timeout.
  Measured: connects/round trips to Docker Desktop's published `127.0.0.1` port (also `::1`, `127.0.0.2`) are
  retransmitted after 0.3–7 s in ~20–40 % of cases; plain TCP loopback between two Windows processes shows the same
  pattern at a lower rate; Docker's `docker exec` stdio stream (named pipe) has < 1 ms round trips. Only a wildcard
  port binding was fast, and binding the database to `0.0.0.0` is not allowed. A Docker Desktop restart did not help.
- **Decision:** `scripts/pentest-env.ps1` starts `scripts/pentest/db-relay.ps1`, which listens on a Unix domain socket
  in `.local/pentest/run/` (Npgsql: rooted path as `Host`) and relays each connection through
  `docker exec -i <db container> nc <container ip> 5432`. The container's own address keeps PostgreSQL's password rule
  in force. Relayed connection strings keep pooled connections for an hour (each new one costs ~100 ms) and allow
  30 s to connect. `-DbPath Direct` keeps the old path for comparison. The targets stay Windows processes (no Linux
  container), so Windows-specific behaviour is still what is tested.
- **Consequences:** Target pages respond in ~10–20 ms; 60 parallel requests take ~0.1 s once the pool is warm (the
  first burst is slow – warm up before race tests). The dev server, tests and the dev database binding are unchanged
  (they still use the slow port; out of scope). Host → target HTTP still crosses loopback TCP.

## ADR-069 – Supported deployment: internal network with Windows authentication only (T36g)
- **Date:** 2026-12-06 · **Status:** Accepted
- **Context:** The penetration test (ADR-067) looked at how the app behaves when it is reached from outside the
  internal network (the PoC's demo tunnel). Windows authentication (Kerberos/NTLM against the domain) is built for
  the internal network; offering it to internet clients exposes directory and server information and lets anyone try
  domain credentials outside the app's own controls. Self-hosters have asked about other sign-in methods.
- **Decision (owner, 2026-12-06):**
  1. The supported deployment is **internal network only, with Windows (AD) authentication**. An IIS site with Windows
     authentication enabled must never be reachable directly from the internet (no port forward, reverse proxy or
     tunnel to it). Stated in DEPLOYMENT.md §1 and SECURITY.md §2.
  2. The temporary demo tunnel (the PoC and any future external feature test) reaches a **separate IIS site with
     anonymous authentication only** (own app pool, loopback binding), never the site that serves the intranet with
     Windows authentication (T36h).
  3. We do not build an alternative login (local accounts, own OIDC). A documented identity contract so a self-hoster
     can plug in ASP.NET Core's OpenID Connect is a low-priority backlog item ("Pluggable authentication").
- **Consequences:** Installation guidance and the demo tunnel scripts follow the rule; the demo login stays a
  temporary PoC feature (ADR-023/044) on its own site. Organisations that need internet access must use their own VPN
  / remote-access solution in front of the internal network, or wait for pluggable authentication.

## ADR-070 – Demo tunnel site: own app pool on the same app folder, dedicated mode in the app (T36h)
- **Date:** 2026-12-07 · **Status:** Accepted
- **Context:** ADR-069 point 2 – the tunnel must reach an IIS site with anonymous authentication only (pentest PT-015:
  through the old loopback binding on the intranet site, IIS answered NTLM handshakes from the internet). IIS
  authentication is per site, not per binding. An in-process ASP.NET Core app allows one app per app pool, and the
  Negotiate handler refuses to run under IIS when the site has Windows authentication off (it throws on every request).
- **Decision:**
  1. `DemoTunnel.ps1` creates a second site `OfficeBooking-Demo` with its own app pool, **physical path = the intranet
     site's app folder** and the same server settings file (one deployment, one version, one configuration), one
     loopback binding, anonymous only, `httpErrors errorMode=Custom`. The old binding on the intranet site is removed.
  2. The demo pool sets `DemoLogin__DedicatedSite=true`: the app does not register Negotiate, the scheme selector always
     picks the demo cookie scheme, and other hosts get 404 (except `/health`). Background jobs (retention, report
     e-mail, reference data) and the file log path are switched/moved by pool environment variables – the intranet
     pool stays the only one running jobs.
  3. Defence in depth in every process with the demo login on: a Windows authentication header on a demo host → 400
     before authentication (`DemoHostGuardMiddleware`).
  4. Install/update scripts stop and start every pool whose site uses the same app folder ("sibling sites") – the
     files are locked by both worker processes, and the database backup needs both stopped.
- **Alternatives rejected:** URL Rewrite rule on the binding (extra IIS module, still Windows auth on the site); a copy
  of the app folder for the demo site (gets stale on updates, runs an old version against a migrated database);
  out-of-process hosting for both sites (changes the supported hosting model for a temporary feature).
- **Consequences:** two worker processes during the PoC (memory, separate user caches: role changes made on the
  intranet site reach a demo session after the 10-minute cache). The demo pool can read the config folder like the
  intranet pool (incl. an optional SMTP file). `DemoTunnel.ps1 -Action Uninstall` (T50) removes site, pool and its
  folder permissions.

## ADR-071 – Request and response hardening from the pentest (T36i)
- **Date:** 2026-12-07 · **Status:** Accepted
- **Context:** the pentest (T36g) left Low/Info findings in the app itself: unexpected methods and malformed input
  answering 200/404/500, missing caching rules, details in anonymous pages and logs. None gives access beyond a role;
  the fixes should be central (middleware, filters, enrichers) so new pages get them without extra code.
- **Decision:**
  1. **Methods:** only GET, HEAD and POST reach the app (405 + `Allow` otherwise, before authentication); `/health` is
     GET/HEAD only. The app has no PUT/DELETE/PATCH endpoints – a future API (backlog) changes this rule on purpose.
  2. **Malformed input:** `%00` in the URL → 400 before any page; the status page reads its code from the route (an
     unreadable form no longer turns every error into "Page not found"); an antiforgery failure on a readable form
     → "Page expired – reload"; an unreadable form larger than the page's request limit → 413 "Upload too large";
     a malformed Negotiate token → 400 + `Connection: close` (Warning, no stack trace).
  3. **Caching:** `Cache-Control: no-store` on every response without its own caching (`TryAdd` when the response
     starts). Endpoints that want caching (static assets, images, logo) set their header themselves.
  4. **Error path without the database:** if re-executing `/Error` fails, an outer middleware sends a static 500 page
     (correlation id, security headers, HSTS). No layout, no database, no user data.
  5. **Logs:** every string property is escaped for control characters by an enricher that runs last – no per-call
     sanitising. Message templates stay constants.
  6. **Less detail for anonymous visitors:** the version is shown to signed-in users only; the footer keeps the name.
  7. **Smaller items:** TempData cookie like the antiforgery cookie (Secure, HttpOnly, Strict); floor plans ≤ 40 MP;
     demo-login dummy hash as costly as the most expensive account; name lookups by id scoped like the data.
- **Alternatives rejected:** stripping NUL from all bound strings (silently changes saved data; a URL with NUL is never
  legitimate); per-call log sanitising (easy to forget); hiding the version everywhere (admins need it for support –
  ADR-061); re-encoding uploaded images (needs an image library – the pixel limit is enough, images are served inert).
- **Consequences:** browsers re-fetch app pages on back/forward (no bfcache for pages); scanners see 405 for OPTIONS;
  a future JSON API must opt in to its methods and caching. Accepted unchanged: PT-008, PT-017 (T36g).

## ADR-072 – Changelog: Keep a Changelog file embedded in the build, shown to signed-in users (T37)
- **Date:** 2026-12-07 · **Status:** Accepted
- **Context:** users and admins want to see what changed, from the version in the footer. A server may run an older
  release than GitHub, so the page must list only what the installed build contains.
- **Decision:**
  1. **Format:** `CHANGELOG.md` in the repository root, [Keep a Changelog 1.1.0](https://keepachangelog.com/en/1.1.0/)
     with SemVer: newest first, `## [X.Y.Z] - YYYY-MM-DD` (release date), groups Added / Changed / Deprecated /
     Removed / Fixed / Security, written for users and admins. Internal changes are left out; Security entries name
     the area, never an open weakness (public repository).
  2. **No version-less fixes on servers:** servers only get versioned packages, so a fix waits under `[Unreleased]`
     and ships as a release (usually a patch). The date is per release, not per entry.
  3. **Source of the page:** the file is an embedded resource of the web assembly. The page therefore always matches
     the running build – no version comparison, no call to GitHub. Stable releases hide `[Unreleased]`; dev and
     pre-release builds show it ("in this build, not released yet").
  4. **Rendering:** a small parser for this restricted format (headings, bullets, `code`, links) into a model, rendered
     by Razor with normal encoding. Links only for http(s). No Markdown library, no raw HTML.
  5. **Access:** `/Changelog` for every signed-in user (like the footer version, ADR-071 §6); not anonymous.
  6. **Release check:** the release workflow refuses a stable tag without a dated section for its version or with a
     non-empty `[Unreleased]`, and uses the section as the GitHub release notes.
  7. **Language:** English only. If the UI is localized later, a translation may add `CHANGELOG.<culture>.md`
     maintained by its translators; the app shows it when present and falls back to the English file.
- **Alternatives rejected:** reading release notes from GitHub at runtime (shows releases the server does not have,
  needs outbound access); a changelog table in the database (another admin page to maintain, out of step with the
  code); generated notes from commit messages (written for developers, not users).
- **Consequences:** every user-visible change adds a line under `[Unreleased]` (CLAUDE.md Definition of Done); cutting
  a release means moving those lines under a dated heading before tagging.

---

## ADR-073 – Deployment hardening of the IIS site and the database roles (T36j)
- **Date:** 2026-12-07 · **Status:** Accepted
- **Context:** the lab part of the pentest (T36f) found deployment defaults that are weaker than they need to be: the
  binding offered TLS 1.0/1.1 with 3DES/CBC (Schannel defaults), Windows authentication without Extended Protection,
  the app role could UPDATE/DELETE audit rows, log rows and the migration history, and IIS's own error pages carry none
  of the app's headers (PT-019..022). The lab server is shared with another project, and customers' servers may host
  other sites: the installer must not change server-wide settings.
- **Decision:**
  1. **TLS per binding:** the installer sets "Disable legacy TLS" on its own binding (`sslFlags` 1 + 64 and the same
     flag on the HTTP.sys `hostnameport` certificate binding, kept in step on every run). On Windows Server 2022 this
     leaves TLS 1.2 with ECDHE/DHE + AES-GCM and TLS 1.3 only (lab: nmap grade A, no 3DES/CBC). Older IIS: warning,
     server default. `-LegacyTls Allow` opts out.
  2. **Extended Protection `Allow`** on the site's Windows authentication (`-ExtendedProtection Allow|Require|None`).
     Edge (NTLM with channel binding) and .NET/PowerShell (Kerberos) sign in; Windows `curl.exe --negotiate` sends a
     wrong binding and gets 401 – documented, `None` as the way out.
  3. **NTLM stays** at site level: `Negotiate:Kerberos` as the only provider still accepted NTLM logons with
     kernel-mode authentication in the lab, so the installer offers no "Kerberos only" switch. Refusing NTLM is a
     server policy (*Restrict NTLM: Incoming NTLM traffic*) – the server owner's decision (DEPLOYMENT.md §11).
  4. Installer choices are stored in `appsettings.Server.json` → `Installer` (ignored by the app): given > stored >
     hardened default, so updates keep an opt-out and harden older installations.
  5. **Append-only logs in the database:** migration `AppRoleLogTablePrivileges` revokes from every grantee except the
     table owner (role names are installation-specific) everything but SELECT/INSERT/DELETE on `audit_entries` and
     `system_logs` (DELETE = retention) and everything but SELECT on `__ef_migrations_history`. Idempotent SQL
     (`RevokeSql`), runs on existing installations with the next update; a migration that recreates one of these
     tables must run it again. Tested with the real `New-OfficeBookingDatabase.sql` + migrations as owner
     (`DatabasePrivilegeTests`).
  6. **IIS error pages without app headers: accepted (PT-022).** `customHeaders` in `web.config` would send every
     header twice on app responses (lab test: `nosniff,nosniff`, two CSPs that intersect to the static one and would
     block the app); the pages are static, contain no user data, HSTS is already pinned by every app response.
- **Alternatives rejected:** changing Schannel/NTLM server-wide from the installer (affects other sites, needs a
  reboot); `Require` as default (refuses clients without channel binding); a database trigger blocking UPDATE (the owner
  could drop it anyway; privileges are the standard tool); URL Rewrite outbound rules for error headers (extra module).
- **Consequences:** clients without TLS 1.2 or with a broken channel binding cannot sign in until the admin opts out;
  the app role can no longer rewrite the audit trail or logs – only delete old rows through retention (a compromised
  app account can still delete them; the owner role and backups remain the record). Down of the migration does not
  re-grant.

## Open questions (to clarify with product owner)

- ~~Floor plan maps vs. list/grid view~~ → answered 2026-11-24: grid first (T15), clickable floor plan
  mapping tool required before v1.0 (T17b); details agreed 2026-11-26 and implemented in T17b (ADR-038).
- ~~Privacy: may regular users see *who* booked a desk, or only that it is occupied?~~ → answered 2026-11-26: **yes,
  names may be shown**, but it becomes a **per-site setting** chosen by the site's Site Admin (or a Global Admin).
  Default for new/existing sites: names shown. Users always see their own bookings; admins/managers of the site always
  see names. Implemented in T17 (occupancy view and booking grid follow the setting).
- UI language: English only, or localization (e.g. Swedish/German) later? → partly answered 2026-12-07: **English for
  now**, localization stays an open backlog item. The changelog is English only; translators may maintain a translated
  changelog with fallback to English (ADR-072).
- ~~Desk features/equipment tags (monitor, docking station, height-adjustable) – needed for v1?~~ → answered
  2026-11-26: yes – **per-site tag list + optional free-text note per desk**, shown in the booking dialog when a desk
  is clicked (plan or grid); booked/unavailable desks show the same dialog with details only. Filter by tag later
  (backlog). Implemented in T17f (ADR-041).
- ~~Desk labels on the floor plan~~ → answered 2026-11-26: rarely relevant → **per-site setting**, default hidden;
  the code stays in the tooltip, accessible name and dialog. Implemented in T17e (ADR-040).
- ~~Desks as shapes on the floor plan~~ → answered 2026-11-26: desks may get a **size** (resize by dragging corners +
  "apply size to selected desks") and **free rotation with snap** to horizontal/vertical; the whole shape shows the
  status colour. Fill style **translucent or solid is a per-site setting** (Site Admin decides). Desks without a size
  keep the dot marker. Implemented in T17g (ADR-042).
- ~~Create/delete desks directly in the floor plan editor~~ → raised 2026-11-26 (plans often have no desks drawn):
  add/copy/delete desks on the plan, same rules as the area pages (booked desks only deactivated). Implemented in T17h
  (ADR-043): changes are saved together with the layout in one transaction.
- Should users have a "home site" defaulted from AD office attribute?
- ~~Should a user be allowed to hold two overlapping bookings (different desks)?~~ → answered 2026-11-24: **no**.
  The `user_id` exclusion constraint on active bookings is always on (no policy flag) – implemented in T04.
  Exception 2026-12-01: guest bookings (ADR-048) – a host may hold several guest desks at the same time.
- ~~"Power users" per site~~ → answered 2026-11-26: a narrower **Site Manager** role (locations + bookings, not policies
  or admins) – ADR-032. Revised 2026-12-01: Power User, Site Manager (no location editing) and Group Manager with
  teams – ADR-053.
- If SQL Server is added (ADR-019): which version does the receiving organization run (2019/2022/2025)?
- ~~Public holidays per country~~ → answered 2026-12-02: warn (greyed, bookable after confirmation), flag existing
  bookings for admins, whole days, Sweden + Germany first, Global Admin calendars / Site Admin details – ADR-063,
  TODO T33/T34. Details (DE per state, English names, selectable + confirmation, reminder also by e-mail) settled and
  implemented in T33.

---

## ADR-074 – Remember the picked day and slot until the end of the day (T38)
- **Date:** 2026-12-07 · **Status:** Accepted (tester feedback via the product owner)
- **Context:** "Book a desk" kept the floor (ADR-034) but not the date: after looking at another day and visiting "My
  bookings", the menu link showed today again. Testers asked for the day to be remembered during the session; the owner
  also asked whether users should be able to turn this off.
- **Decision:**
  1. **What:** the day picked on "Book a desk" (date, slot, custom times) or on "Occupancy" (date only – the slot from
     the booking page is kept) is stored in the functional cookie `ob.lastDay` (`date|slot|start|end|pickedOn`, HttpOnly,
     SameSite=Lax, `Secure` on HTTPS, max age 1 day). A malformed value is ignored.
  2. **How long:** only on the site-local day it was picked on (`pickedOn` = the shown site's today, checked by the
     server). The next day both pages start on today again – also when a browser restores session cookies
     ("continue where you left off"), which is why a plain session cookie was not enough.
  3. **When it is used:** only when the query has no `date` (and, for the slot, no `slot`) – links, the day arrows, the
     form and the post-redirect always carry their own day; an invalid date in the query still counts as a pick and
     shows the default day. The booking page ignores a remembered day in the past (possible from "Occupancy") or after
     the floor's last bookable day (falls back to the default day); the slot still applies.
  4. **When it is written:** only when the user picked something (date or slot in the query) and, on the booking page,
     the day can be booked (today … last bookable day). Merely opening a page writes nothing.
  5. **Not mistaken for today:** both pages show a chip "Tomorrow" / "In N days" / "N days ago" next to the shown day
     when it is not today; the "Today" button already exists on both pages.
  6. **No user setting (yet):** the behaviour is the same for everyone; a profile option "Start on today / Remember the
     last day" was considered and left as an open item (TODO backlog) until users ask for it.
- **Alternatives rejected:** a session cookie without the server-side day check (lives for weeks with session restore);
  browser `sessionStorage` + JavaScript (does not survive the menu links without a script rewriting them, and the pages
  must work without JavaScript); storing the day in the user's profile in the database (a write on every day change for
  a short-lived convenience).
- **Consequences:** no schema change; one more small functional cookie (no personal data). A user on two sites in
  different time zones may see the remembered day ignored a little earlier or later around midnight – acceptable.
