# Architecture

> Status: **initial design – under development.** Sections marked *(planned)* are not built yet.
> Update this file whenever a task changes the structure. Rationale lives in [DECISIONS.md](DECISIONS.md).

## 1. Overview

OfficeBooking is a server-rendered ASP.NET Core (.NET 10) web application hosted in IIS with
Windows Authentication, backed by PostgreSQL via EF Core. It follows Clean Architecture: the
domain and application layers have no dependency on web, database or Active Directory concerns.

```text
                 ┌──────────────────────────────────────────────┐
 Browser ──IWA──▶│ IIS (ANCM, in-process)                      │
 (Bootstrap 5)   │  OfficeBooking.Web  (Razor Pages, /api/v1)   │
                 │     │ uses                                   │
                 │  OfficeBooking.Application (use cases)       │
                 │     │ uses                                   │
                 │  OfficeBooking.Domain (entities, rules)      │
                 │  OfficeBooking.Infrastructure ───────────────┼──▶ PostgreSQL
                 │     (EF Core, AD lookup, log sink, jobs)     │──▶ Active Directory (LDAP)
                 └──────────────────────────────────────────────┘
```

## 2. Solution layout

```text
OfficeBooking.sln
global.json                    # SDK pin (10.0.x, latestFeature)
.editorconfig                  # code style, enforced in build (EnforceCodeStyleInBuild)
Directory.Build.props          # shared: net10.0, nullable, warnings-as-errors, analyzers
Directory.Packages.props       # central package version management
dotnet-tools.json              # local tools (dotnet-ef) – run `dotnet tool restore`
src/
  OfficeBooking.Domain/        # entities, enums, value objects, domain exceptions. No package deps.
  OfficeBooking.Application/   # use-case services, DTOs, validators, interfaces (ports),
                               # authorization abstractions (ICurrentUser, IAccessScope)
  OfficeBooking.Infrastructure/# EF Core DbContext + configurations, AD directory service,
                               # Postgres log sink, audit interceptor, background jobs, clock
  OfficeBooking.Migrations.PostgreSql/ # EF Core migrations for PostgreSQL only (ADR-019)
  OfficeBooking.Web/           # Razor Pages UI, auth setup, middleware, view components,
                               # wwwroot (Bootstrap/Chart.js served locally), minimal API /api/v1
tests/
  OfficeBooking.Domain.Tests/        # xUnit, pure unit tests
  OfficeBooking.Application.Tests/   # xUnit, services with fakes
  OfficeBooking.Integration.Tests/   # WebApplicationFactory + Testcontainers PostgreSQL
  OfficeBooking.E2E.Tests/           # Playwright for .NET, browser flows against Kestrel (ADR-058)
deploy/
  docker-compose.dev.yml       # local PostgreSQL for development
  New-OfficeBookingPackage.ps1 # build: publish + migration bundle -> artifacts/package.zip (ADR-028)
  Install-OfficeBooking.ps1    # server: IIS site/app pool/ACLs/settings/migrations, idempotent (ADR-028)
  Update-OfficeBooking.ps1     # server: update from GitHub Releases, backup, rollback (ADR-064)
  tests/                       # Pester tests of the updater's helpers
scripts/                       # dev helper scripts (PowerShell)
.github/workflows/             # ci.yml (build + all tests), release.yml (tag vX.Y.Z -> GitHub Release, ADR-064)
docs/                          # this documentation
```

Each `src` project has an `AssemblyMarker` type used for DI scanning and architecture tests
(`ArchitectureTests` in the test projects assert the dependency rule below).

Dependency rule: `Web → Application → Domain`, `Infrastructure → Application → Domain`,
`Web → Infrastructure` **only** in the composition root (`Program.cs` / `DependencyInjection.cs`).
`OfficeBooking.Migrations.PostgreSql → Infrastructure`; Web references the migrations assembly only so it is
deployed and can be loaded by name (`MigrationsAssembly`).

## 3. Layers

### Domain
- Entities with private setters, static factory methods and behavior methods (e.g. `Booking.Cancel(by, now)`);
  domain methods receive `now` explicitly, application services get it from `IClock`.
- Namespaces: `Common` (base types, `IClock`, `Guard`, exceptions), `Locations` (Site, Building, Floor, Area,
  Desk, ResourceType), `Users` (User, UserRoleAssignment, AppRole), `Bookings` (Booking, BookingStatus),
  `Policies` (BookingPolicy, BookingPolicySettings, BookingRequest, PolicyViolation/PolicyEvaluation),
  `Auditing` (AuditEntry), `Logging` (SystemLog), `Settings` (AppSetting), `Integration` (IntegrationOutboxMessage).
- Base types: `Entity` (Guid v7 `Id`), `AuditableEntity` (`CreatedAt/By`, `ModifiedAt/By` – set by the
  persistence layer), `SoftDeletableEntity` implementing `ISoftDeletable` (`IsActive`, `DeactivatedAt`,
  idempotent `Deactivate/Reactivate`). `IAudited` marks entities whose changes go to `audit_entries`
  (all location entities, Booking, BookingPolicy, UserRoleAssignment, AppSetting – **not** User).
- Errors: `DomainValidationException` (bad input) and `BusinessRuleException` (invalid state transition), both
  `DomainException` with a stable `Code`. Policy rules don't throw – `BookingPolicy.Evaluate` returns all
  `PolicyViolation`s plus the resolved UTC interval.
- Max lengths are `const` fields on the entities (`Site.NameMaxLength`, …) for reuse in EF configurations.
- Timestamps are `DateTimeOffset` normalized to offset 0 (maps to `timestamptz` in Npgsql).
- `IClock` lives in `Domain.Common`; `SystemClock` (Infrastructure) is registered as singleton.

### Application
- One service per feature area (`BookingService`, `LocationAdminService`, `DashboardQueries`,
  `SystemLogQueries`, …) behind interfaces; thin page models call these.
- System logs (T18, ADR-037): `Admin/Logs/SystemLogQueries` (`ISystemLogQueries`) – scoped search with paging, detail with
  related entries (same correlation id), sites for the filter; `SystemLogLevels` (minimum-level filter).
- Audit viewer (T19, ADR-039): `Admin/Audit/AuditQueries` (`IAuditQueries`) – scoped search with paging, entity labels
  (one query per entity type on the page, fallback to a name stored in the entry), detail with old/new values
  (`AuditValues`) and related entries; `AuditEntityTypes` (all `IAudited` domain classes) and `AuditActionNames`.
- Input validation (FluentValidation or hand-written validators – see DECISIONS).
- Admin use cases (T10, ADR-029) return `AdminResult`/`AdminResult<T>` (`Success`/`NotFound`/`Forbidden`/`Invalid`/`Conflict`);
  `Web/Ui/AdminResults` maps them to 404/403/ModelState. `Admin/Locations/LocationAdminService` (sites + buildings T10; floors,
  areas, desks in the partial `LocationAdminService.Hierarchy.cs`, T11/ADR-030) authorizes with `IAccessScope` against the
  site id loaded from the DB. `DeskCodeRange` expands bulk-add ranges (`A01-A20`). Edit forms carry the row
  version as an opaque string (`Common/Persistence/RowVersions`). `Common/TimeZones/TimeZoneCatalog` lists IANA zones for pickers.
- Booking policies (T12, ADR-031): `Policies/BookingPolicyResolver` (`IBookingPolicyResolver`) returns the
  `EffectivePolicy` of a site = site override ?? global default ?? built-in `BookingPolicySettings.Default`, with its
  `PolicySource` – **booking validation (T14) must use it**. `Policies/PolicyPreview` runs `BookingPolicy.Evaluate` for each
  allowed slot of the next bookable date (admin preview). `Admin/Policies/PolicyAdminService` edits the global default
  (Global Admin) and site overrides (scoped), removing an override deletes the row.
- Users & roles (T13, ADR-032): `Admin/Users/UserAdminService` (`IUserAdminService`) – user list (search, paging), user
  detail, site roles (Site Admin / Site Manager / Power User) for users and AD groups, Global Admin assignments and GUI groups,
  deactivate/reactivate, refresh from AD; refuses removing the last way to become Global Admin. After a change it calls
  `IUserAccessCache` (`InvalidateUser(sid)` / `InvalidateAll()` for group mappings) so roles apply on the next request.
- Bookings (T14, ADR-033): `Bookings/BookingService` (`IBookingService`) – create (for oneself, or for another user by a
  manager of the desk's site), cancel, reschedule. Policy via `IBookingPolicyResolver`, overlap pre-check, ownership via
  `BookingAccess.RoleFor` (owner / manager = `CanManageSite`), outbox messages from `BookingEvents` in the same save,
  `BookingResult` outcomes, `BookingSummary` with site-local times. Create/reschedule run in a transaction that first takes
  a desk + user write lock (`Common/Persistence/IBookingWriteLock`, T15) so concurrent requests queue instead of
  deadlocking at the exclusion constraints; a save aborted with `TransientDatabaseException` is still retried.
  Guest bookings (T17m, ADR-048): `GuestInput` on create (managers of the site only), host = `user_id`; they lock only
  the desk and skip the user overlap/quota rules. `Bookings/BookingUserLookup` (`IBookingUserLookup`) finds/resolves the
  colleague or host for the booking page's person picker.
- Admin dashboard (T21, ADR-052): `Admin/Dashboard/DashboardQueries` (`IDashboardQueries`) – KPIs, daily series, top
  desks/users and utilization per site or floor for a period; page `/Admin/Dashboard` + `wwwroot/js/dashboard.js` (Chart.js).
- Attendance (T28, ADR-054): `Admin/Attendance/AttendanceQueries` (`IAttendanceQueries`) – booked days per person, team
  and month on one site (whole site for `CanSeeSiteAttendance`, own teams for Group Managers; members via
  `ITeamMembership`); page `/Admin/Attendance` (server-rendered tables, no script), linked from the team page.
- Monthly report (T29, ADR-055): `Admin/Reports/MonthlyReportService` (`IMonthlyReportService`) – one month of one site
  built from `IDashboardQueries` + `IAttendanceQueries` (parts per role), shown as a printable page (`/Admin/Reports/View`,
  print stylesheet – the browser saves it as PDF; audited `ReportViewed`) or downloaded as CSV (`MonthlyReportCsv`,
  audited `ReportExported`); picker `/Admin/Reports`. The scheduled e-mail (T30) will link to the report page.
- Site bookings and site people (T17n, ADR-049): `Admin/Bookings/SiteBookingsQueries` (`ISiteBookingsQueries`) – a
  site's bookings with filters (site-local date range, floor, status, person/guest search, user) and paging, plus
  `GetManagedBookingAsync` for the move page; `Admin/Bookings/SiteUsersQueries` (`ISiteUsersQueries`) – who can book on
  a site and how (group grant, own grant, role; group members via `IDirectoryService.GetGroupMemberSidsAsync` matched to
  signed-in users by SID; unresolved groups reported, booked users then listed as "unverified"). Both check
  `CanManageBookings` on the site read from the DB (Power Users and Site Managers included). Pages `/Admin/Bookings` (cancel via
  `IBookingService`) and `/Admin/Bookings/People`; moving reuses `/MyBookings/Reschedule/{id}?returnUrl=` (local URLs
  only). `DeskAvailabilityQueries` treats `IgnoreBookingId` of a managed booking as "moving for its owner" (owner's
  quota and overlaps).
- Find colleague (T17o, ADR-049): `Bookings/ColleagueFinder` (`IColleagueFinder`) – active users by display name
  (min 2 chars, max 20 people), their active internal bookings of the next 14 days filtered in memory by
  `SiteReach.CanReach` + `BookedByVisibility.CanSeeNames` (own bookings always); each item carries the booking-page
  selection (`MyBookingsQueries.CurrentRequest`). Page `/Colleagues`; the booking page takes `?highlight={deskId}`
  (display only) and marks the desk on plan + grid (`is-highlighted`, `data-ob-highlight`; floor-plan.js zooms to it).
- My bookings (T16, ADR-035): `Bookings/MyBookingsQueries` (`IMyBookingsQueries`) – the current user's upcoming/history
  bookings (paged) with site-local times, state and whether they can still be changed (cutoff for owners, not for
  managers), plus one own booking for the reschedule page. `BookingSelection.IgnoreBookingId` lets the availability
  query show the grid as if the booking being moved did not exist.
- Occupancy (T17, ADR-036): `Bookings/OccupancyQueries` (`IOccupancyQueries`) – per site and site-local day the capacity
  and occupied desks of every active floor (aggregated in SQL), and per floor the desks per area with the day's
  non-cancelled bookings (site-local times, `IsMine`, name when visible). Rules in `Bookings/Occupancy` (`Percent`,
  `DayUtc`); privacy rule in `Bookings/BookedByVisibility` (site `ShowBookedBy` or `CanManageSite`).
- Booking read side (T15, ADR-034): `Bookings/DeskAvailabilityQueries` (`IDeskAvailabilityQueries`) – location tree of
  active sites/buildings/floors with active desks, and per floor + slot the status of every active desk
  (`Free`/`Booked`/`Mine`/`Unavailable`), the policy's form options (`BookingOptions`), violations for the slot and the
  user's own overlapping booking. Who booked (`DeskAvailability.BookedBy`) only when `BookedByVisibility` allows it
  (T17). `Normalize` fills a partial `BookingSelection` with
  policy defaults (first allowed slot, first bookable day, workday for custom times).
- Authorization checks expressed via `IAccessScope` (ADR-053): `CanAdministerSite` (Site Admin/Global Admin: settings,
  policy, booking access, roles), `CanAdministerLocations` (same people: buildings … desks, floor plans, equipment tags)
  and `CanManageBookings` (adds Site Managers and Power Users: book for others/guests, names, cancel/move, site lists,
  dashboard, site always reachable); query filters `WhereAdministrable` / `WhereBookingsManageable`.
- Read side uses projection queries (`AsNoTracking`, `Select` to DTO) – no generic repository
  over EF; `IAppDbContext` interface exposes `DbSet`s to the application layer.

### Infrastructure
- `Persistence/AppDbContext` implements `IAppDbContext` (Application). `SaveChanges(Async)` translates DB errors via
  `IDbExceptionTranslator`. Provider-neutral entity configurations in `Persistence/Configurations/`
  (keys, lengths, indexes, FKs = Restrict, enums as text); stamps by `Persistence/Interceptors/AuditableEntityStampInterceptor`
  (`IClock` + `ICurrentActor`; the Web layer registers `HttpContextCurrentActor` = signed-in `DOMAIN\name`, `system` outside requests).
- `Persistence/PostgreSql/`: registration (`UseNpgsql`, snake_case, migrations assembly, history table
  `__ef_migrations_history`), `PostgreSqlModelCustomizer` (btree_gist, jsonb, `xmin` row versions, NULLS NOT DISTINCT,
  check constraints), `PostgreSqlExceptionTranslator` (`23P01` → `BookingConflictException`, `23505` →
  `UniqueConstraintViolationException`, `23503` → `ReferenceConstraintViolationException`, `40P01`/`40001` →
  `TransientDatabaseException`), `PostgreSqlConstraintNames`, `PostgreSqlBookingWriteLock` (`pg_advisory_xact_lock`,
  transaction-scoped, keys sorted).
- `Persistence/DatabaseInitializer` (startup: migrate if `Database:MigrateAtStartup`, seed if `Database:SeedDevData`) and
  `Persistence/Seeding/DevDataSeeder` (fictional data, Development/Testing only – startup guard).
  `Persistence/ReferenceDataJob` + `Seeding/ReferenceDataSeeder` (T24, ADR-059): every environment, in the background
  after startup – creates the global default booking policy with the built-in defaults when missing (audited as
  `system`; retried while the database is unreachable; `Database:EnsureReferenceData`).
  Schema details: [DATABASE.md](DATABASE.md).
- **Provider portability (ADR-019):** only PostgreSQL is implemented, but provider-specific code (naming,
  column types, concurrency token, exclusion constraints, raw SQL, DB error translation, log writer) lives
  only in `Persistence/PostgreSql/` and `OfficeBooking.Migrations.PostgreSql`, selected by `Database:Provider`.
  Application code and shared entity configurations must stay provider-neutral (no `EF.Functions.*`, no JSON
  operators, no provider error codes) so SQL Server Standard can be added later.
- `Persistence/Interceptors/AuditSaveChangesInterceptor` (T09, ADR-027) – adds an `AuditEntry` per added/modified/deleted
  `IAudited` entity to the same SaveChanges (same transaction): old/new values as JSON (changed properties only for
  updates; no key, row version or stamps), actions `Created`/`Modified`/`Deleted` + `Deactivated`/`Reactivated`/
  `BookingCancelled`/`BookingRescheduled`, user from `ICurrentActor`, correlation id from `ICorrelationContext`
  (Web: `HttpContextCorrelationContext` = `TraceIdentifier`, as in the logs), site via `AuditSiteResolver` (tracked
  entities first, then one query per hierarchy level). A failed save discards its unsaved audit entries.
- `Security/Directory/`: `IDirectoryService` (Application port) implemented by `ActiveDirectoryDirectoryService`
  (System.DirectoryServices.AccountManagement, Windows only; display name, mail, `physicalDeliveryOfficeName`, nested
  groups; group members (T17n) by one paged LDAP search on nested membership + `primaryGroupID`, reading only
  `objectSid`; returns nothing and backs off 5 min when the machine is not domain-joined or no DC answers) and
  `FakeDirectoryService` (fictional `FakeDirectoryAccounts`, shared with the dev seeder). Selected by `Directory:Provider`
  (`ActiveDirectory` default, `Fake` only in Development/Testing – startup guard); optional `Directory:Domain`.
  Every provider is wrapped in `CachingDirectoryService` (T25, ADR-060): group members cached per server for
  `Directory:GroupMemberCacheDuration` (5 min), one shared call per group. The Fake provider can add the generated
  scale accounts of `scripts/perf-db.ps1` (`Directory:FakeGeneratedUsers`, ADR-060).
- `Logging/` (T08, ADR-026): `SystemLogSink` (Serilog `IBatchedLogEventSink`) + `SystemLogEventMapper` (provider-neutral:
  `LogProperties` → columns, rest → JSON) + `ISystemLogWriter`, implemented by `Persistence/PostgreSql/PostgreSqlSystemLogWriter`
  (binary `COPY`, own data source without logging). `WriteTo.SystemLogDatabase(configuration)` wires it up from
  `SystemLogs:*` and `Database:Provider`. `Persistence/DbContextLogging` downgrades EF's command/save/query failure events
  to Debug (the exception is logged where it is handled).
- Hosted services: `ReferenceDataJob` (first-run reference data, T24), `RetentionCleanupJob` (logs/audit), `ReportMailJob`
  (monthly report e-mail, T30), `OutboxDispatcher` *(planned, no-op initially)*.

### Web
- Startup: `AddInfrastructure(configuration, environment)` validates `Database:*` (unknown provider or dev seed outside
  Development/Testing fails fast), then `InitializeDatabaseAsync` runs before the app starts listening.
- Endpoints so far: `/health` (ASP.NET Core health checks; JSON `{status, checks[{name,status,durationMs}]}`,
  503 when unhealthy, no exception details), `/` (Book a desk), `/MyBookings`, `/Occupancy`,
  `/Error`, `/status/{code}`, `/Dev/StyleGuide` (Development/Testing only).
- UI shell (T05, ADR-021): `Pages/Shared/_Layout.cshtml` (sticky navbar with sections + role-gated Admin dropdown (T07) +
  user menu, environment badge outside Production, footer with version for signed-in users, linking to
  `/Changelog` – the embedded `CHANGELOG.md` of the build, parsed by `Application/Common/Changelog`, rendered by
  `Ui/ChangelogHtml` without raw HTML; T37, ADR-072), `_StatusMessages` (toasts),
  `_ComingSoon` (placeholder state). Helpers in `Web/Ui/`: `StatusMessages` (`TempData.AddStatusMessage(level, text)`
  before a redirect – shown once, HTML-encoded), `Navigation.IsActive/ActiveClass` (current section), `AppInfo`.
- Theme: `wwwroot/css/site.css` – CSS variables `--ob-*` (brand, surfaces, desk status colours) mapped onto
  Bootstrap variables; reusable classes `ob-page-header`, `ob-state`, `ob-status-*`. Reference: `/Dev/StyleGuide`.
- Errors: `UseExceptionHandler("/Error")` outside Development and `UseStatusCodePagesWithReExecute("/status/{0}")`
  everywhere; both pages are `[AllowAnonymous]`, keep the status code and show the correlation id
  (`HttpContext.TraceIdentifier`) but never exception details. Request hardening (T36i, ADR-071,
  `Web/Security/RequestHardening.cs`): `UseFallbackErrorPage` (static 500 if `/Error` itself fails),
  `UseAllowedMethodsOnly` (GET/HEAD/POST, else 405), `UseNoNulInUrl` (400); `AntiforgeryFailureMarker` (global MVC
  filter) lets `/status/400` say "Page expired" and turns oversized unreadable uploads into 413; `UseSecurityHeaders`
  also adds `Cache-Control: no-store` when a response sets no caching; `ControlCharacterEscapingEnricher` (Serilog,
  last enricher) escapes control characters in logged values.
- Composition root calls `AddInfrastructure(configuration)` (Infrastructure `DependencyInjection.cs`), which
  requires `ConnectionStrings:OfficeBooking` (fails fast otherwise) and registers the `database` health check (tag `db`).
- Razor Pages, areas: `/` (booking – T15: filter site/building/floor/date/slot as GET query `site`,`building`,`floor`,`date`,`slot`,`start`,`end`; last floor in cookie `ob.lastFloor`; T38: picked day + slot in cookie `ob.lastDay` until the end of that day (`Ui/RememberedDay`, ADR-074); grid per area; `OnPostBook` → `IBookingService.CreateAsync` → PRG + toast; confirmation dialog in `wwwroot/js/booking.js`, `?desk=` inline confirmation without JavaScript; grid/slot fields shared as partials `_DeskGrid`/`_SlotPicker`; T17p: day arrows, `?handler=DeskDays` JSON + `Dates` for booking several days, partial `_DeskDays`; T32: both render the calendar layout of `Ui/DeskDayCalendar`), `/MyBookings` (T16: tabs `?tab=History`, `?p=` paging, `OnPostCancel` + dialog `wwwroot/js/my-bookings.js`, `?cancel=` inline confirmation; T17p: `OnPostCancelSelected` with checkboxes, `Confirmed=false` → inline confirmation), `/MyBookings/Reschedule/{id}` (own bookings only, `OnPostMove` → `RescheduleAsync`), `/Occupancy` (T17: GET `site`,`floor`,`date`; site summary table + floor detail per area; reads `ob.lastFloor`, reads/writes the date of `ob.lastDay`; `wwwroot/js/occupancy.js` submits on change; read only, links to `/` for booking), `/Profile`, `/Admin` (start page; `/Admin/Settings` placeholder is Global Admin only; `/Admin/Sites` list, `Create` (Global Admin), `Details/{id}`, `Edit/{id}`, `/Admin/Sites/{siteId}/Buildings/Create`, `/Admin/Sites/Buildings/Edit/{id}` – T10, ADR-029; `/Admin/Sites/Buildings/Details/{id}`, `Floors/{Details,Edit}/{id}`, `Areas/{Details,Edit}/{id}`, `Desks/Edit/{id}`, child creation under the parent's route e.g. `/Admin/Sites/Areas/{areaId}/Desks/{Create,Bulk}` – T11, ADR-030; shared partials `_LocationBreadcrumb`, `_LocationHeader`, `_ChildRowActions`, base `LocationChildrenPageModel`); `/Admin/Policies` overview, `/Admin/Policies/Global` (Global Admin), `/Admin/Policies/Site/{siteId}` (editor + preview) – T12, ADR-031; `/Admin/Users` (list), `/Admin/Users/Details/{id}`,
  `/Admin/Users/GlobalAdmins` (Global Admin), `/Admin/Sites/{siteId}/Access` (admins & managers of a site) – T13, ADR-032; `/Admin/Logs` + `/Admin/Logs/Details/{id}` (Site/Global Admin, `Ui/LogDisplay`, `?back=` keeps the list filter) – T18, ADR-037; `/Admin/Audit` (`?type=&id=` = history of one entity) + `/Admin/Audit/Details/{id}` (Site/Global Admin, `Ui/AuditDisplay`, partial `_AuditHistoryLink` on site/building/floor/area/desk pages and occupancy bookings) – T19, ADR-039;
  `/Dev/*` (Development/Testing).
- Authentication (T06, ADR-022, `Web/Security/`): the default scheme is a policy scheme (`OfficeBooking`) that forwards to
  **Negotiate** (Kestrel; forwards to IIS Windows Auth when hosted in IIS) or – only when registered – to
  **DevImpersonation**. `UserProvisioningClaimsTransformation` maps the principal's primary SID to a `users` row via
  `IUserProvisioningService` (create on first sign-in, refresh directory data after `Identity:DirectoryRefreshInterval`,
  record last seen), caches it per server for `Identity:UserCacheDuration` (per-SID striped lock; retries on unique /
  row-version races between servers) and adds the claims `ob:user_id` + `ob:display_name`.
- Authorization: **fallback policy = authenticated + `ob:user_id` claim**, so deactivated or unprovisioned users get 403;
  anonymous only `/health`, static assets, `/Error`, `/status/{code}`, `/Dev/Impersonate`. On anonymous endpoints a
  database failure during provisioning is logged and ignored (health/error pages keep working).
- Roles (T07, ADR-024, `Web/Security/AppAuthorization.cs`): the claims transformation also resolves roles
  (`IUserAccessResolver`: DB assignments, AD groups from `Authorization:GlobalAdminGroups` via `IDirectoryService`,
  bootstrap list; T13: GUI group mappings `role_group_mappings`) and caches them with the user (`UserAccessCache` adds a
  generation number for "invalidate all"); claims `ob:role` (`GlobalAdmin`/`SiteAdmin`/`SiteManager`/`PowerUser`) + one
  `ob:admin_site` per administered site, one `ob:managed_site` per site managed only and one `ob:power_user_site` per
  site with Power User only (the highest role per site wins: Site Admin > Site Manager > Power User); Group Managers
  (T27) get `ob:role=GroupManager`, one `ob:team_site` per site with an own team and one `ob:team_member`
  (`siteId|userId`) per team member, resolved by `ITeamMembership` (direct members + AD group members via
  `IDirectoryService.GetGroupMemberSidsAsync`, active users who signed in once). Policies `RequireGlobalAdmin`,
  `RequireAnyAdmin` (folder convention on `/Admin`; a test asserts every `/Admin` endpoint carries it),
  `RequireSiteOrGlobalAdmin` (`/Admin/Users`, `/Admin/Policies`, `/Admin/Logs`, `/Admin/Audit`, the whole `/Admin/Sites`
  folder – not Site Managers / Power Users); resource-based `SiteAdminRequirement` with `SiteResource(siteId)`; scoped `IAccessScope`
  (`ClaimsAccessScope`) + `WhereAdministrable(scope, x => x.SiteId)` for admin queries. Admin sections are listed once in
  `Pages/Admin/Index.cshtml.cs` (`AdminSection` with a minimum `AdminLevel`) and drive both the start page and the
  role-gated Admin menu.
- Logging (T08, `Web/Logging/`): `AddAppLogging` (Serilog from configuration + `HttpContextLogEnricher` + database sink),
  `UseAppRequestLogging` (one summary event per request, module `Http`), `UseAppExceptionHandling` (outside Development:
  `UnhandledExceptionHandler` logs once at Error, then `/Error` page or ProblemDetails for `/api` / JSON clients),
  `/Dev/Throw` (Development/Testing) forces an exception. `AdminConfigurationLog` logs config-sourced admin groups at startup.
- Middleware order: (demo tunnel forwarded headers) → security headers (T22, ADR-057) → request logging → exception handler
  (non-Development) → HSTS (non-Development) → demo host guard (demo login only: Windows auth headers on a demo host → 400;
  dedicated demo site: other hosts → 404) → status code pages → `NegotiateHandshakeMiddleware` (no status page for NTLM
  handshake legs) → HTTPS redirect → routing → authN (+ provisioning) → authZ → endpoints.
- CSP without `unsafe-inline` (ADR-057): no inline scripts/styles in views; server-computed positions/sizes are rendered as
  `data-ob-style` and applied by `site.js` via the CSSOM; page data for scripts goes in `<script type="application/json">`.
- All assets (Bootstrap 5, Bootstrap Icons, Chart.js) served from `wwwroot/lib` – **no CDN**
  (internal network may lack internet access). Versions in `wwwroot/lib/README.md`. jQuery is loaded only by
  `_ValidationScriptsPartial` (form pages); `site.js` is vanilla JS.

## 4. Data model (summary)

Column-level detail: EF configurations and [DATABASE.md](DATABASE.md) (ERD, indexes, constraints); this is the conceptual model.

```text
sites ─< buildings ─< floors ─< areas ─< desks ─< bookings >─ users
  │                                        │
  ├─< booking_policies (site_id NULL = global default)
  ├── holiday_calendars ─< holidays   (sites.holiday_calendar_id; + site_holiday_opt_outs, site_closure_days)
  ├─< user_role_assignments (site_id NULL for GlobalAdmin) >─ users
  └─< role_group_mappings (AD group → role; site_id NULL for GlobalAdmin)

audit_entries     system_logs     app_settings     integration_outbox_messages
desk_features (tags) >─< desks   (planned)
```

Key entities:

| Entity | Notes |
|--------|-------|
| `Site` | Name, Code, **TimeZoneId (IANA)**, Address, IsActive, ExternalId |
| `SiteAccessGrant` | Who can see and book a site (T17k – ADR-046): AD group or user, until further notice or through a last day; closed by default. Resolved at sign-in with the roles (`UserAccess.BookingSites`, claim `ob:booking_site`), checked through `IAccessScope.CanBookOnSite`/`SiteReach` in the booking queries and `BookingService` |
| `Building`, `Floor`, `Area` | Name, SortOrder, IsActive; a floor has at most one `FloorPlan` (T17b, ADR-038); areas are also created/renamed in the floor plan editor, saved with the layout (T17i – ADR-045) |
| `Desk` | Code (unique per site), Name, `ResourceType` (Desk; MeetingRoom later), Capacity, IsBookable, IsActive, `QrToken` (future check-in), ExternalId, Note (T17f); plan position (and optional size/rotation, T17g – ADR-042) in `FloorPlanDesk` (T17b); equipment tags via `DeskEquipment` (T17f); created/copied/deleted on the area pages or in the floor plan editor, where the changes are saved with the layout in one transaction (T17h – ADR-043) |
| `EquipmentTag` | Per-site equipment list (Name unique per site, SortOrder, IsActive) – ADR-041 |
| `HolidayCalendar`, `Holiday` | Public holiday calendar (Global Admin) with whole-day entries, generated per year from built-in rules (`HolidayRules`: SE, DE + 16 states) or imported (iCal/CSV) – T33, ADR-063. A site follows one calendar (`Site.HolidayCalendarId`), may switch single holidays off (`SiteHolidayOptOut`) and add `SiteClosureDay`s. Read through `ISiteHolidays`; booking a holiday needs a confirmation (`BookingOutcome.HolidayNotConfirmed`), dashboard/attendance count it as closed. `Booking.HolidayConfirmed` + `IHolidayBookingFlags` list unconfirmed bookings on holidays for site admins, who keep/cancel/move them (T34) |
| `User` | **ObjectSid** (stable AD key), DomainUsername (`DOMAIN\name`), DisplayName, Email, AdOffice, HomeSiteId, LastSeenAt, IsActive |
| `UserRoleAssignment` | UserId, Role (`SiteAdmin`/`SiteManager`/`PowerUser`/`GlobalAdmin`), SiteId (nullable) – one site role per user and site (`AppRole.GroupManager` exists only as a label – never stored) |
| `Team`, `TeamMember` | Team on one site with one Group Manager (`ManagerUserId`) and an optional name (T27 – ADR-053); members are users or AD groups (`TeamMember.SiteId` repeats the team's site for audit scoping). Managed on `/Admin/Teams` (`ITeamAdminService`), resolved by `ITeamMembership`; audited, hard-deleted |
| `RoleGroupMapping` | GroupName, NormalizedGroupName, Role, SiteId (nullable) – AD group managed in the GUI (T13) |
| `Booking` | DeskId, UserId, **StartUtc, EndUtc**, Status (Active/Cancelled/Completed/NoShow), CheckedInAt, CancelledAt/By, ExternalCalendarEventId, row version |
| `BookingPolicy` | SiteId (null = global), AllowedModes (FullDay/HalfDay/Custom flags), workday start/end, MaxDaysAhead, MaxDuration, MaxActiveBookingsPerUser, AllowWeekends, CancellationCutoff, CheckInRequired (future), AutoReleaseMinutes (future) |
| `AuditEntry` | Timestamp, UserId/Username, EntityType, EntityId, Action, OldValues (jsonb), NewValues (jsonb), SiteId, CorrelationId |
| `SystemLog` | Timestamp, Level, Message, MessageTemplate, Module, Action, Username, SiteId, Exception, StackTrace, CorrelationId, RequestPath, Properties (jsonb) |
| `AppSetting` | Key/Value for runtime-configurable settings (e.g. retention days) |
| `IntegrationOutboxMessage` | Type, Payload (jsonb), OccurredAt, ProcessedAt, Attempts – for Graph/Teams later |

### Booking integrity (core rule)
1. Application layer validates policy + checks overlap (friendly error).
2. **Database guarantees it**: `btree_gist` exclusion constraints
   - `EXCLUDE USING gist (desk_id WITH =, tstzrange(start_utc, end_utc, '[)') WITH &&) WHERE (status = 'Active')`
   - same on `user_id` – always on: a user can never hold two overlapping active bookings (product owner 2026-11-24).
     Guest bookings (`guest_name IS NOT NULL`) are exempt – a host may hold several guest desks at once (ADR-048).
3. A violated constraint (SQLSTATE `23P01`) is translated in Infrastructure to `BookingConflictException` → user message
   "Desk already booked" and logged as a Warning with module `Booking`, action `CreateBooking` (T14). Simultaneous
   conflicting inserts may instead deadlock (`40P01`); the booking service retries and then gets the `23P01`.

Times are stored as UTC `timestamptz`; the UI converts using the **site's** time zone
(a user in Site B booking Site A sees Site A local time).

Bookings are never hard-deleted (history); cancellation sets status + timestamps.
Location entities are deactivated, not deleted, once referenced by bookings.

## 5. Authentication & authorization

- Identity: Windows principal → `User` row upserted by SID on first request (cached 10 min per server, directory data
  refreshed at most hourly) with data from AD (display name, mail, `physicalDeliveryOfficeName`); without directory data
  the sign-in name is used as display name. `/Profile` shows it (read-only).
- Roles:
  - **User** – every authenticated domain user.
  - **PowerUser** (T26, ADR-053) – per site (user assignment or AD group): books for anyone and for guests on the site,
    always sees who booked, cancels/moves others' bookings, Site bookings + People lists, dashboard.
  - **GroupManager** (T27, ADR-053) – owner of a team on a site (not a site role, combines with any role): books for the
    team's members and for guests (host: self or a member – also members without own site access), sees their names on
    sites that hide names, cancels/moves their bookings, Site bookings + People lists filtered to the team, own teams
    read-only on `/Admin/Teams`; reaches the site; attendance of their own teams (T28). No dashboard.
  - **SiteManager** (T13, ADR-032; redefined in T26, ADR-053) – per site: like Power User, plus team management (T27);
    attendance per person and team for the whole site (T28). No location administration since T26.
  - **SiteAdmin** – per site (user assignment or AD group in `role_group_mappings`): everything on the site, incl.
    locations/floor plans and granting site roles there.
  - **GlobalAdmin** – AD group listed in config `Authorization:GlobalAdminGroups` **or** added in the GUI, **or** DB
    assignment, **or** bootstrap list `Authorization:BootstrapGlobalAdmins` (only while no active user has a DB
    GlobalAdmin assignment – ADR-024).
  - Roles are resolved at sign-in and cached with the user (`Identity:UserCacheDuration`); admin changes call
    `IUserAccessCache` so they apply on the next request on this server (other servers: after the cache period).
- Policies: `RequireGlobalAdmin`, `RequireAnyAdmin`; site-scoped operations use a resource-based
  handler `SiteAdminRequirement(siteId)`. Every admin query is filtered through `IAccessScope`.
- Development/Testing only: `DevImpersonation` lets a developer act as any existing user (switcher `/Dev/Impersonate` →
  cookie `ob.dev-impersonate`; tests use header `X-Dev-Impersonate`; optional `DevImpersonation:DefaultUser`). It issues
  a Windows-like principal (name + SID), so provisioning and roles behave exactly as for real users. Red banner while
  active; startup fails if enabled outside Development/Testing (see [SECURITY.md](SECURITY.md)).
- PoC test only: **demo login** (`DemoLogin` section, ADR-044) – on configured demo hosts the policy scheme selector
  forwards to the cookie scheme `DemoLogin` (`/templogin`, local accounts → `DEMO\name` + fictional SID, so provisioning
  and roles are unchanged); `DemoDirectoryService` decorates `IDirectoryService` for the demo SIDs. Reached through a
  Cloudflare quick tunnel to a separate, anonymous-only IIS site (own app pool, same app folder; ADR-069/ADR-070). That
  process runs with `DemoLogin:DedicatedSite=true`: Negotiate is not registered at all, every request uses the demo
  scheme. How-to in [DEMO-LOGIN.md](DEMO-LOGIN.md).

## 6. Logging, errors, audit

- **Serilog** (library only, no external platform; `preserveStaticLogger` – no global `Log.Logger`) with sinks: console,
  rolling file (`logs/officebooking-.log`, daily, 31 files, 100 MB roll-over – section `Serilog`), PostgreSQL `system_logs`
  (batched, own sink – section `SystemLogs`: `MinimumLevel` Information, `RequestLogMinimumLevel` Warning, batch size,
  period, queue limit, retry limit). A database outage never fails a request: batches are retried with back-off, then
  dropped (Serilog `SelfLog`).
- Enrichment: `CorrelationId` (= `HttpContext.TraceIdentifier`), `RequestPath` (original path, also during `/Error` and
  `/status` re-execution) and `Username` from the current request (`HttpContextLogEnricher`); `Module`, `Action`, `SiteId`
  from the logging scope – services call `logger.BeginOperation(module, action, siteId)` (Application
  `Common/Logging/LogScopes`; property names in `LogProperties`). These map to columns; all other properties go to
  `system_logs.properties` (jsonb).
- Levels stored with the requirement names: Trace, Debug, Information, Warning, Error, **Critical** (Serilog Fatal).
- Global exception handling (outside Development): `UseExceptionHandler` + `UnhandledExceptionHandler` → logs Error with
  stack trace (module `Web`, action = endpoint), shows friendly error page with correlation id or ProblemDetails
  (`correlationId` extension) – no exception details to users. The framework's own duplicate log is suppressed.
- Request summaries ("HTTP GET /x responded 200 in 12 ms", module `Http`): 5xx → Warning, `/health` and static files →
  Debug, else Information. They reach the database only from Warning (file gets everything).
- Known business failures (conflicts, policy violations) are logged at Warning with no stack trace. EF Core's own
  "Failed executing DbCommand"/save/query failure events are Debug – the code that handles (or doesn't handle) the
  exception logs it.
- Startup: config-sourced Global Admin groups (Information) and bootstrap admins (Warning) are logged (module `Security`,
  ADR-025); a startup failure after the host is built is logged at Critical before the process exits.
- Retention (T20, ADR-051): `RetentionCleanupJob` (hosted service, daily, first run 5 min after start) runs
  `IRetentionCleanupService`: batched deletes of `system_logs` older than `Logging:RetentionDays` (AppSetting,
  default 90) and `audit_entries` older than `Audit:RetentionDays` (default 730), rolled log files older than
  `Logging:FileRetentionDays` (default 31, `ILogFileCleaner`), and anonymisation of guest names on bookings that ended
  more than `Bookings:GuestDataRetentionDays` ago (default 90; audited as `GuestAnonymized` without old values).
  Defaults live in code (`SystemSettingKeys`); Global Admins edit them and can run the cleanup on `/Admin/Settings`.
  Each run logs one Information event (module `Retention`).
- Report e-mail (T30, ADR-056): `ReportMailJob` (hosted service in Infrastructure, off unless `ReportMail:Enabled`,
  checks every 15 min) runs `IReportMailService`: per active site, due on the first open day of the month at
  `ReportMail:SendTime` (site-local) for the month before, within `CatchUpWindow`. Subscribers (`report_subscriptions`)
  get one e-mail each with **links only** to `/Admin/Reports/View`; their rights are resolved like at sign-in
  (`IUserAccessResolver` → `UserAccessScope`, the same site list as the report pages via
  `MonthlyReportService.ListSitesAsync(db, scope, userId)`). `report_mail_deliveries` makes it idempotent and drives
  retries. Sending goes through `IEmailSender` (Application) → `SmtpEmailSender` (MailKit, section `Smtp`). Module
  `Reports`, action `SendReportMail`; logs name user ids, never addresses. Global Admins check the SMTP status and send a
  test e-mail to themselves on System settings (`IEmailTestService`, action `SendTestEmail`).
- **Version and update status (T35e, ADR-064):** `IUpdateStatusService` (Application/Admin/Updates, Global Admin only)
  combines `IAppVersion` (assembly informational version) with `IUpdaterStatusSource` – Infrastructure
  `UpdaterStatusFileReader` reads the server updater's `update-status.json` (`Updater:StatusFile`, default next to the
  server settings file via `ServerSettings`). Shown read-only on System settings.
- **Pausing automatic updates (T35f, ADR-065):** `IAutomaticUpdateSwitchService` (Application/Admin/Updates, Global
  Admin only) stores `Updates:AutomaticInstalls` in `app_settings` (audited) and derives the server's ceiling from the
  status file; the SYSTEM updater reads the row with its migration account before an unattended install. The app can
  only pause, never trigger or widen updates.
- Holiday reminder (T33, ADR-063): the same job then runs `IHolidayReminderService` (own scope; module `Holidays`,
  action `SendHolidayReminder`): calendars used by an active site that lack the current year – or, from 1 October, next
  year (`HolidayCoverage`) – are e-mailed once per year to the Global Admins who opted in
  (`holiday_reminder_subscriptions`; Global Admin right re-resolved at send time; `holiday_reminder_deliveries` for
  idempotency/retries). The same list is shown on `/Admin` and `/Admin/Holidays` without e-mail.
- Branding (T31, ADR-061): app name and logo come from `IBrandingProvider` (Application, singleton; reads
  `app_settings` `Branding:*` + `brand_logos` through its own scope, cached 1 min, cleared by `IBrandingAdminService`
  after a change; a database error falls back to the default name). Used by `_Layout` (header via partial `_Brand`,
  `<title>`, footer), the printed monthly report, the e-mails (subject/closing line) and `SmtpEmailSender` (sender
  name when `Smtp:FromName` is empty). Edited on System settings (Global Admin). The logo is served by the anonymous
  `GET /branding/logo?v=<hash prefix>` (`BrandingEndpoints`; detected type, `nosniff`, sandbox CSP, 1-year cache for the
  current version). Image detection (PNG/JPEG/WebP from the bytes) is shared with floor plans: `ImageFormatDetector`.
  Header layout: the brand gives way first (name ellipsis, then hidden by `site.js` when only a stub fits, header
  `.is-tight` lets menu items wrap as a last resort).
- Admin "System Logs" page (T18, ADR-037): `/Admin/Logs` filters by user, UTC date range, minimum level, site, module,
  free text and correlation id (GET query, 50 per page); `/Admin/Logs/Details/{id}` shows exception, stack trace,
  properties and the other entries of the same request. Global Admins see everything, Site Admins only their sites.
- **Audit trail** (ADR-010, ADR-027): `audit_entries` is written only by `AuditSaveChangesInterceptor`, never by services.
  `audit_entries.correlation_id` = `system_logs.correlation_id` of the same request, so the audit viewer (T19) links
  to the logs (`/Admin/Logs?cid=`). Seeding and background jobs are audited as user `system` without correlation id.

## 7. Future integrations – preparation

| Future feature | Prepared by |
|----------------|-------------|
| Outlook/Exchange, Graph | `Booking.ExternalCalendarEventId`, outbox events `BookingCreated/Cancelled` |
| Teams notifications | Outbox + `INotificationService` port (no-op implementation) |
| QR check-in | `Desk.QrToken`, `Booking.CheckedInAt`, policy `CheckInRequired/AutoReleaseMinutes` |
| Meeting rooms | `Desk.ResourceType` + `Capacity` (bookable resource abstraction) |
| Occupancy / Power BI | `reporting` schema with read-only SQL views + dedicated read-only DB role |
| External systems | `ExternalId` columns on sites/desks/users; versioned `/api/v1` |

## 8. Deployment (target)

- IIS on Windows Server, ASP.NET Core Hosting Bundle (.NET 10), in-process hosting.
- IIS site authentication: Windows **and** anonymous enabled (anonymous only serves `/health` and error-page assets;
  the app's fallback policy challenges everything else) - ADR-028. HTTPS host-name binding with SNI.
- App pool identity = gMSA/service account with DB access (Npgsql) and AD read access.
- Migrations applied via EF **migration bundle** (`efbundle.exe`) during deployment, not at
  app start in Production.
- Configuration: server settings file `<InstallRoot>\config\appsettings.Server.json` (path in the app pool environment
  variable `OFFICEBOOKING_SETTINGS_FILE`, written by `deploy/Install-OfficeBooking.ps1`) + environment variables;
  secrets never in repo (ADR-028).
- First deployment: lab IIS + real AD (T08b, ADR-015). Production guide: `docs/DEPLOYMENT.md`.
- Releases: tag `vX.Y.Z` on `main` → GitHub Actions (`.github/workflows/`) tests, builds the package and publishes a
  GitHub Release; servers update themselves from those releases (`deploy/Update-OfficeBooking.ps1`, ADR-064).
