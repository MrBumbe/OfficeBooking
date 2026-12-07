# TODO – Task Plan

> One task ≈ one focused session. Work top-down; a task may start only when its dependencies are done.
> Finish every task per the **Definition of Done** in [CLAUDE.md](CLAUDE.md) (tests, GUI check,
> docs, commit) and tick it here in the same commit. Add discovered work as new tasks rather than
> growing the current one.
>
> Status: `[ ]` todo · `[~]` in progress · `[x]` done · `[-]` dropped (say why)

## Phase 0 – Foundation

- [x] **T00 – Project docs & repository setup**
  - git repo, `.gitignore`, `CLAUDE.md`, `TODO.md`, `docs/*` (architecture, decisions, security,
    requirements, testing), git-ignored `.local/` for sensitive session notes.

- [x] **T01 – Solution scaffold** *(deps: T00)*
  - `OfficeBooking.sln`, projects per ARCHITECTURE §2 (src + Domain/Application/Integration test projects),
    project references obeying the dependency rule.
  - `Directory.Build.props` (net10.0, nullable, implicit usings, `TreatWarningsAsErrors`, analyzers),
    `Directory.Packages.props` (central versions), `.editorconfig`, `global.json` pinning SDK 10.
  - Web project: Razor Pages template stripped to a minimal page; `/health` endpoint.
  - **Done when:** `dotnet build` and `dotnet test` pass with zero warnings; app starts and `/health` returns 200.

- [x] **T02 – Dev infrastructure: PostgreSQL** *(deps: T01)*
  - `deploy/docker-compose.dev.yml` (PostgreSQL 17, volume, healthcheck), `.local/dev.env` (generated
    password), `deploy/dev.env.example` (placeholders), `scripts/dev-db.ps1` (up/down/reset/psql).
  - Connection string via user-secrets (`ConnectionStrings:OfficeBooking`); document in README.
  - `/health` includes a DB check (`AspNetCore.HealthChecks.NpgSql` or EF DbContext check).
  - **Done when:** `scripts/dev-db.ps1 up` starts DB, `/health` reports Healthy incl. DB.

- [x] **T03 – Domain model** *(deps: T01)*
  - Base types (`Entity`, `AuditableEntity`, `ISoftDeletable`, `IAudited`), `IClock`.
  - Entities: Site, Building, Floor, Area, Desk (+ `ResourceType`), User, UserRoleAssignment, Booking,
    BookingPolicy, AuditEntry, SystemLog, AppSetting, IntegrationOutboxMessage.
  - Behavior: `Booking.Create/Cancel/Reschedule` invariants (start < end, cancel only active, etc.),
    `BookingPolicy` evaluation (allowed modes, max days ahead, duration, weekends) returning violations.
  - **Done when:** unit tests cover invariants and policy evaluation (incl. time-zone/DST edge case).

- [x] **T04 – EF Core persistence & initial migration** *(deps: T02, T03)*
  - `AppDbContext`, configurations (snake_case, lengths, unique indexes e.g. desk code per site,
    FK delete behaviors = Restrict), `xmin` concurrency, `btree_gist` extension + exclusion constraints
    on bookings (desk overlap, user overlap – **user overlap is always enforced**, product owner 2026-11-24) via migration SQL.
  - Provider portability per **ADR-019**: `Database:Provider` setting (only `PostgreSql`), migrations in
    `OfficeBooking.Migrations.PostgreSql`, provider-specific mapping isolated in `Persistence/PostgreSql/`,
    shadow concurrency token, normalized columns for case-insensitive lookups, DB error translation in Infrastructure.
  - Initial migration; dev auto-migrate at startup; dev seed data (2 fictional sites, hierarchy, ~40 desks, test users).
  - Integration test project with Testcontainers: migration applies; overlapping booking insert fails with 23P01.
  - **Done when:** migration applies on empty DB, integration tests green, `docs/DATABASE.md` created (ERD + constraints).
  - Follow-ups found: production first-run reference data (global default policy, default app settings) – see T24;
    EF logs two harmless "Failed executing DbCommand" errors when migrating an empty DB (history table probe) –
    filter/downgrade in T08 so they don't land in `system_logs` as errors.

- [x] **T05 – Web shell & design system** *(deps: T01)*
  - Vendored Bootstrap 5.3, Bootstrap Icons, (Chart.js later) in `wwwroot/lib` + README with versions.
  - `_Layout`: top navbar (app name, booking, my bookings, occupancy, Admin dropdown placeholder, user
    display), footer, toasts/alerts partial, friendly error page with correlation id, 404/403 pages.
  - Clean theme (CSS variables), responsive check at 1440px and 390px.
  - **Done when:** screenshots desktop + mobile reviewed (Playwright script in `scripts/`), no console errors.
  - Follow-ups found: user menu + Profile entry are placeholders (T06); Admin dropdown must be role-gated and its
    entries linked as admin pages arrive (T07, T10–T21); style guide inline styles vs. CSP (T22).

## Phase 1 – Identity, security, cross-cutting

- [x] **T06 – Windows Authentication & user provisioning** *(deps: T04, T05)*
  - Negotiate auth (Kestrel) / IIS integration; fallback policy = authenticated (`/health` stays anonymous – it exposes no details).
  - `IDirectoryService` port: `ActiveDirectoryDirectoryService` (SID, display name, mail, office, groups)
    with graceful fallback when machine isn't domain-joined; `FakeDirectoryService` for dev/test.
  - Middleware/claims transformation: upsert `User` (by SID), cache, add internal user id claim.
  - `DevImpersonation` handler + user switcher (Development/Testing only) + red banner; startup guard.
  - Navbar shows display name (replace "Not signed in" in the `_Layout` user menu); profile page shows
    username/display name/email/site (enable the disabled "Profile" menu entry).
  - **Done when:** works with real Windows login locally AND with impersonation; integration tests
    incl. "Production refuses impersonation".
  - Follow-ups found: role claims + group check (T07: `IDirectoryService.GetGroupNamesAsync` or Windows token groups);
    invalidate the user cache (`UserProvisioningClaimsTransformation.CacheKey`) on role change / deactivation (T13);
    verify Kerberos/NTLM + AD lookup with the app pool identity in IIS (T08b); `web.config` with anonymous auth off (T24);
    home site is not derived from the AD office yet (open question in DECISIONS).

- [x] **T07 – Role-based authorization** *(deps: T06)*
  - Roles via claims transformation: AD group(s) → GlobalAdmin, DB assignments, bootstrap admins from config.
  - Policies `RequireGlobalAdmin`, `RequireAnyAdmin`; resource handler `SiteAdminRequirement`;
    `IAccessScope` service (administrable site ids).
  - Admin area skeleton `/Admin` protected; menu items visible per role (hide the T05 placeholder Admin dropdown
    for regular users; `Navigation.IsActive("/Admin")` already highlights sub-pages).
  - **Done when:** tests for User/SiteAdmin/GlobalAdmin allowed + forbidden paths pass.
  - Follow-ups found: admin sections are listed in `Pages/Admin/Index.cshtml.cs` (`AdminSection`) – set `Page` when T10–T21
    add a page (menu + start page follow); T13 must remove the user's cache entry on role change (roles are cached with
    the user); verify AD group lookup (`GetAuthorizationGroups`) with the app pool identity in the lab (T08b);
    `/Admin/Settings` is a placeholder for T20.

- [x] **T08 – Structured logging & error handling** *(deps: T04)*
  - Serilog config from appsettings; console + rolling file (configurable path/retention) + own batched
    PostgreSQL sink to `system_logs` (columns per ARCHITECTURE §4); shared batching/mapping + small
    provider-specific writer (ADR-019).
  - Enrichers: CorrelationId, Username, SiteId, Module, Action; request logging.
  - `IExceptionHandler` → log Error with stack trace; friendly page / ProblemDetails for API.
  - Startup log (Information) of the config-sourced Global Admin groups and bootstrap entries (Warning if bootstrap
    entries are set) – ADR-025.
  - **Done when:** forced test exception appears in DB + file with all fields; integration test verifies sink.
  - Follow-ups found: production/lab needs an absolute `Serilog:WriteTo:File:Args:path` + folder ACLs (T08b/T24); new
    services tag their logs with `logger.BeginOperation(module, action, siteId)` so the portal can filter by site (T10+,
    T14); System Logs portal (T18) can rely on `Module` `Http`/`Web`/`Security`/`Identity`/`Database` and level names
    Trace…Critical (ADR-026).

- [x] **T09 – Audit trail** *(deps: T04, T06)*
  - `AuditSaveChangesInterceptor` for `IAudited` entities: Created/Modified/Deleted (+ domain-specific
    action names e.g. `BookingCancelled`), old/new JSON (changed properties only for updates), user, site, correlation id.
  - **Done when:** integration tests cover desk create/modify/delete and booking create/modify/cancel.
  - Follow-ups found: new audited entity types with a site (e.g. T13 Site Admin group mappings, Global Admin DB groups,
    T17b floor plans) must be added to `AuditSiteResolver`; the audit viewer (T19) can join `audit_entries.correlation_id`
    to `system_logs.correlation_id`; retention of audit rows (personal data: usernames) is T20.

- [x] **T08b – First lab deployment (IIS + real Active Directory)** *(deps: T07, T08)*
  - Execute the isolation plan in `.local/LAB.md` on the shared lab host (own IIS site with SNI host binding,
    own app pool/folders, own DB + role, own AD test users/groups). **Never touch the other project's resources.**
  - Reusable scripts: `deploy/Install-OfficeBooking.ps1` (generic, parameterized, committed) and lab-specific
    wrappers in `.local/scripts/` (git-ignored). Migration bundle for schema.
  - The install script **asks for the Global Admin AD group(s)** (and optional bootstrap admin) and writes them to the
    server configuration – nobody edits the file by hand (ADR-025). Config file ACL: writable by administrators only,
    read-only for the app pool identity.
  - Verify Windows login (Kerberos/NTLM) with real AD users per role from the lab client browser;
    screenshots; DB rows created.
  - **Done when:** app answers on its own host name, roles work with real AD accounts, the other lab app
    still answers 200 afterwards.
  - Done 2026-11-25 (ADR-028): `deploy/New-OfficeBookingPackage.ps1` + `deploy/Install-OfficeBooking.ps1`, server settings
    file (`OFFICEBOOKING_SETTINGS_FILE`), Kerberos verified for 4 AD test users, User/SiteAdmin/GlobalAdmin as expected.
  - Follow-ups found: persist Data Protection keys explicitly (`data\keys`, ACL) before antiforgery/cookies matter
    (T22/T24); the installer does not yet remove `Server`/`X-Powered-By` headers (T22); production app pool identity =
    gMSA instead of ApplicationPoolIdentity (T24); lab CRL is not reachable for strict revocation checks (curl needs
    `--ssl-no-revoke`; browsers soft-fail) - lab only. Lab site `LAB-A` + Site Admin assignment were inserted with SQL
    (no audit rows) because the admin GUI comes in T10/T13 - replace them via the GUI later.

## Phase 2 – Administration

- [x] **T10 – Admin: Sites & Buildings** *(deps: T07, T09)*
  - List/create/edit/deactivate; site fields incl. time zone picker; site scoping (SiteAdmin sees own sites,
    only GlobalAdmin creates sites). Validation + unique names/codes.
  - **Done when:** GUI tested for both admin roles; forbidden tests; audit entries created.
  - Done 2026-11-25 (ADR-029): `LocationAdminService` + `/Admin/Sites/*` pages, unique site/building names (migration
    `LocationUniqueNames`), row-version conflicts, IANA time zone picker; 20 integration tests (allowed/forbidden per role, audit).
  - Follow-ups found: T11 extends `LocationAdminService`/`AdminResult`/`PageClient` and the site details page (building →
    floors link); T14/T15 must treat inactive site/building/floor/area as not bookable; hard delete of unreferenced
    locations (ADR-011) not offered yet – decide in T11; lab site `LAB-A` (inserted by SQL in T08b) can now be managed in the GUI.

- [x] **T11 – Admin: Floors, Areas, Desks** *(deps: T10)*
  - Hierarchical navigation (breadcrumbs), CRUD + deactivate, sort order, desk bookable toggle,
    bulk-add desks (e.g. "A01–A20").
  - **Done when:** GUI tested; cannot hard-delete referenced items; audit entries created.
  - Done 2026-11-25 (ADR-030): `LocationAdminService.Hierarchy.cs`, `DeskCodeRange`, pages Buildings/Floors/Areas details +
    Floors/Areas/Desks create/edit + desk bulk-add; delete of unreferenced buildings/floors/areas/desks (FK violations
    translated to `ReferenceConstraintViolationException`); migration `FloorAreaUniqueNames`; admin start page merges
    "Sites & buildings" + "Floors, areas & desks" into "Locations". `site.js` fix: a submit click right after a field
    with a server-side error was lost (blur re-validation moved the button) – affected T10 forms too.
  - Follow-ups found: T14/T15 must check `desks.is_bookable` plus every ancestor's `is_active`; desk resource type /
    capacity editing when meeting rooms arrive; natural sort of desk codes (A2 before A10) only matters for unpadded codes.

- [x] **T12 – Admin: Booking policies** *(deps: T10, T03)*
  - Global default + per-site override editor (modes full/half/custom, workday hours, max days ahead,
    max duration, max active bookings, weekends, cancellation cutoff). Effective-policy preview.
  - **Done when:** policy changes affect booking validation (test) and are audited.
  - Done 2026-11-25 (ADR-031): `PolicyAdminService` (Application/Admin/Policies), `IBookingPolicyResolver` + `EffectivePolicy`
    (override ?? global ?? built-in default), `PolicyPreview`; pages `/Admin/Policies` (overview), `/Global` (Global Admin),
    `/Site/{siteId}` (editor + preview, "Use global default" removes the override); link from site details.
    Tests: 7 application, 14 integration (allowed/forbidden per role, validation, conflicts, audit, effect on `Evaluate`).
  - Follow-ups found: T14 must use `IBookingPolicyResolver` (not query `booking_policies` itself); the "power user"
    question may narrow who edits site policies (T13).

- [x] **T13 – Admin: Users & roles** *(deps: T07)*
  - User list (search, paging), user detail, assign/revoke SiteAdmin per site, GlobalAdmin assignment
    (GlobalAdmin only), refresh-from-AD button, deactivate user.
  - **Global Admin AD groups in the GUI** (ADR-025, GlobalAdmin only): add/remove groups stored in the database
    (audited); groups from server configuration shown read-only ("from server configuration"); validate that the group
    exists in AD when the directory is reachable; refuse removing the last path to Global Admin (no config group, no
    other DB group, no active GlobalAdmin assignment). Resolver reads config **and** DB groups. Invalidate role caches
    after a change.
  - **Site Admin per site via users and/or AD groups** (ADR-025, GUI only): assign one or more users or AD groups as
    Site Admin of a site (new table for group mappings, audited, `IAccessScope`-scoped: Site Admins manage only their
    sites). Resolver maps group membership to `ob:admin_site` claims. Clarify "power user" role first (DECISIONS open questions).
  - **Done when:** role changes take effect on next request (cache invalidation) and are audited.
  - Done 2026-11-26 (ADR-032): new role **Site Manager** (locations, later bookings; not settings/policy/admins);
    `UserAdminService`, `role_group_mappings` (migration `SiteManagerRoleAndGroupMappings`), `IUserAccessCache`;
    pages `/Admin/Users`, `/Admin/Users/Details/{id}`, `/Admin/Users/GlobalAdmins`, `/Admin/Sites/{siteId}/Access`.
    Tests: domain role/group rules, access scope rules, 26 integration tests (allowed/forbidden per role, audit,
    immediate effect, group mappings, last Global Admin path).
  - Follow-ups: T14/T16 – Site Managers manage bookings on their sites (`CanManageSite`); add a person before their first
    sign-in (directory lookup by name) if the owner wants it.

## Phase 3 – Booking

- [x] **T14 – Booking application service** *(deps: T04, T09, T12)*
  - Create/cancel/reschedule with policy validation, overlap pre-check, 23P01 → `BookingConflictException` (translated in Infrastructure, ADR-019),
    concurrency handling, site time-zone conversion, ownership rules. Logging with Module=Booking.
  - Outbox message on create/cancel (no dispatcher yet).
  - **Done when:** unit + integration tests incl. concurrent double-booking race (parallel inserts → one wins).
  - Done 2026-11-26 (ADR-033): `IBookingService` (Application/Bookings: `BookingService`, `BookingResult`, `BookingAccess`,
    `BookingEvents`); managers (`CanManageSite`) book for others and change any booking on their sites, owners are bound by
    the cancellation cutoff (cancel + reschedule); outbox also for reschedule. Found on the way: simultaneous conflicting
    inserts can **deadlock (40P01)** in PostgreSQL → new `TransientDatabaseException` + retry in the service.
    Tests: 10 application, 26 service integration tests (8 parallel contenders → one wins; race lost at the DB made
    deterministic; roles allowed/forbidden; audit, outbox, logs) + deadlock translation test. No UI, no migration.
  - Follow-ups: T15 maps `BookingResult` outcomes to messages; T16 needs a "my bookings" query (service has commands only);
    T21/T25 may want a DB-level guard for `MaxActiveBookingsPerUser` if the best-effort count proves too weak.

- [x] **T15 – Booking UI: find & book a desk** *(deps: T14, T06)*
  - Choose site → building → floor (remember last choice), date picker, mode per policy (full/AM/PM/custom).
  - Availability grid per area (free / booked / mine / unavailable), book with confirmation, friendly errors.
  - **Done when:** GUI flow tested desktop + mobile; double-booking attempt shows "Desk already booked".
  - Done 2026-11-26 (ADR-034): `IDeskAvailabilityQueries` (Application/Bookings) + home page `/` (GET filter, grid per area,
    confirmation dialog `booking.js` with no-JS fallback, PRG + toasts, last floor in cookie `ob.lastFloor`). Grid never
    shows who booked (privacy question still open). Found on the way: several simultaneous bookings of one desk could
    deadlock in chains for ~40 s → new `IBookingWriteLock` (PostgreSQL advisory xact lock per desk + user) in
    create/reschedule. Tests: 96 domain, 72 application, 254 integration; GUI flow driven desktop + mobile (two users, the
    second gets "Desk already booked for the selected time.").
  - Follow-ups: UI for managers to book for another user (service supports it) – T16 or later; T17 decides what the
    privacy setting reveals.

- [x] **T16 – My bookings** *(deps: T15)*
  - Upcoming + history tabs, cancel (with cutoff rule), reschedule, empty states.
  - **Done when:** GUI tested; history retained after cancel.
  - Done 2026-11-26 (ADR-035): `IMyBookingsQueries` (own bookings only, paged history, `CanChange` with the cutoff rule),
    `/MyBookings` (tabs, cancel dialog `my-bookings.js` + no-JS fallback), `/MyBookings/Reschedule/{id}` (same site, grid
    via `BookingSelection.IgnoreBookingId`, current desk marked). Shared partials `_DeskGrid`/`_SlotPicker`, `Ui/BookingDisplay`.
    Tests: 96 domain, 78 application, 274 integration; GUI flow book → reschedule → cancel → history driven desktop + mobile.
  - Follow-ups: manager UI to see/change other users' bookings on their sites (and book for others); reschedule to another
    site (now: cancel + rebook).

- [x] **T17 – Occupancy by date** *(deps: T15)*
  - Per site/floor/date overview: occupancy %, per-area grid, who sits where (respecting privacy setting).
  - Privacy setting (owner 2026-11-26): per site, set by Site Admin / Global Admin, default "show who booked"
    (site entity + migration + site edit page); apply it in the occupancy view and the T15 booking grid.
  - **Done when:** GUI tested; performance OK with seeded large data (see T25).
  - Done 2026-11-26 (ADR-036): `sites.show_booked_by` + migration `SiteShowBookedBy`, checkbox on the site edit page,
    `BookedByVisibility` (setting or site staff), names in the booking grid; `IOccupancyQueries` + `/Occupancy` (site
    summary per floor, floor detail per area with bookings, prev/today/next, `occupancy.js`). Tests: 97 domain, 96
    application, 288 integration (allowed + forbidden name visibility). GUI driven desktop + mobile (names on/off,
    site admin toggle). Perf: 5 000 desks / ~515k bookings → `/Occupancy` 60–95 ms.
  - Follow-ups: AM/PM or hourly breakdown in the occupancy view if wanted; T17b floor plan reuses `FloorOccupancy`.

- [x] **T17b – Floor plan mapping & click-to-book** *(deps: T11, T15, T17 — required before v1.0)*
  - Admin tool per floor: upload a floor plan image (stored in DB/file store, validated type/size), place and
    move desks on the plan (drag & drop, position X/Y relative to image), mark areas; audited.
  - Booking UI: floor plan view next to the grid – desks coloured by status (free/booked/mine/unavailable),
    click a desk to book it; occupancy view reuses the same map. Keyboard/mobile fallback = existing grid.
  - **Details to be discussed with the product owner before starting** (image format/SVG, area shapes,
    zoom/pan, multiple plans per floor).
  - **Done when:** admin can map desks on a floor and a user can book by clicking a desk; GUI tested desktop + mobile.
  - Done 2026-11-26 (ADR-038; owner: PNG/JPEG/WebP, rectangles, zoom + pan, one plan per floor – keep room for more):
    `floor_plans` + `floor_plan_images` + `floor_plan_desks` + `floor_plan_areas` (migration `FloorPlans`),
    `FloorPlanImageInspector` (type from header), `IFloorPlanAdminService`, `IFloorPlanQueries`, image endpoint
    `/floor-plans/{id}/image`, editor `/Admin/Sites/Floors/Plan/{floorId}` (`floor-plan-editor.js`), `_FloorPlan` partial
    + `floor-plan.js` on booking, reschedule and occupancy pages. Tests: 116 domain, 127 application, 333 integration.
    GUI driven desktop + mobile (upload, place 11 desks, draw 2 areas, save, book by clicking a marker, zoom/pan).
  - Follow-ups: T22 CSP must allow the inline `style` positions of plan markers/areas; several plans per floor (relax
    `ix_floor_plans_floor_id`, plan picker) when large offices need it; optional desk labels/tooltips on touch.

- [x] **T17e – Floor plan: hide desk labels (per-site setting)** *(deps: T17b)*
  - Owner 2026-11-26: desk codes on the plan markers are rarely relevant → per-site setting
    `Site.ShowDeskLabelsOnPlan` (Site Admin / Global Admin, next to `ShowBookedBy`), **default hidden** (new and
    existing sites; migration). Hidden = marker without text; code/name still in the title, accessible name and the
    booking dialog. Editor always shows labels. Audited like other site settings.
  - **Done when:** allowed/forbidden tests for changing the setting; plan renders with and without labels (desktop +
    mobile screenshots); docs (ADR, DATABASE.md) updated.
  - Done 2026-11-26 (ADR-040): migration `SiteShowDeskLabelsOnPlan`, site form checkbox + details row,
    `FloorPlanLayout.ShowDeskLabels`, `is-unlabelled` dot markers. Tests: 117 domain, 153 application, 376 integration.
    GUI: booking/occupancy plan off + on, site edit/details, click on a dot opens the booking dialog (desktop + mobile).

- [x] **T17f – Desk equipment tags + desk details on click** *(deps: T17b, T17e)*
  - Owner 2026-11-26: **tags + free text**. Per-site equipment list managed by Site Admin / Site Manager (e.g. "Dual
    monitors", "Height-adjustable", "Docking station"; deactivate once used, no hardcoded tags) + per desk: tick tags
    and an optional free-text note (length-limited, plain text, encoded on output). All audited.
  - Click behaviour: clicking a desk (plan marker or grid) opens the **existing booking dialog**, which now also shows
    the desk's details (name/code, area, tags, note); booked/unavailable desks open the same dialog with details only
    (no book button). Nothing entered → only the basic details (code/name, area). Still one click + confirm to book.
  - **Done when:** tag CRUD + desk assignment tests (allowed/forbidden, scope via `IAccessScope`, cross-site tag
    rejected); dialog shows details for free/booked/unavailable desks; GUI tested desktop + mobile; ADR + DATABASE.md.
  - Follow-up (backlog): filter desks by tag on the booking page.
  - Done 2026-11-26 (ADR-041): `equipment_tags` + `desk_equipment` + `desks.note` (migration `DeskEquipmentAndNotes`),
    `IEquipmentAdminService`, pages `/Admin/Sites/{siteId}/Equipment` + `/Admin/Sites/Equipment/{id}/Edit`, tags + note on
    the desk form, tags on the area page, desk dialog for every desk on booking + reschedule pages (JSON data block,
    `booking.js`). Tests: 124 domain, 153 application, 387 integration. GUI: tag admin, desk form, dialog for free /
    booked / own desks from grid, plan marker and keyboard (desktop + mobile), reschedule dialog.

- [x] **T17g – Floor plan: desks as sized, rotatable shapes coloured by status** *(deps: T17b, T17e)*
  - Owner 2026-11-26: instead of a dot, a desk can cover its real footprint on the plan so the whole desk shows the
    status colour (green free, red booked, blue mine, hatched not bookable).
  - Model: `floor_plan_desks` gets optional `width`, `height` (both as fractions of the image **width**, so the aspect
    ratio survives rotation on non-square images) and `rotation` (degrees 0–359.9). No size = today's dot/label marker
    (existing layouts unchanged). Audited as part of the layout save (migration).
  - Editor: select a desk → drag corner handles to resize, rotation handle for **free rotation with snap** to
    0/90/180/270° (within a few degrees; hold a modifier key to disable snapping), "Apply this size to selected desks"
    (multi-select) to size many identical desks at once, "Reset to dot". Keyboard: nudge size/rotation with modifiers.
  - Site setting (Site Admin / Global Admin, next to T17e's setting): desk shape fill **translucent** (status colour
    over the drawing, clear border; default) or **solid**. Desk code in the centre only when T17e's setting is on.
  - Viewing: rotated rectangle positioned by its centre; status still in title/accessible name (not colour only);
    minimum tap target on phones (invisible hit area when the shape is tiny); zoom/pan unchanged; click = booking dialog.
  - **Done when:** domain tests (bounds, rotation normalisation, snap helper if server-side), layout save with size/
    rotation (allowed/forbidden, validation, audit), setting allowed/forbidden; editor + booking/occupancy driven in the
    GUI on desktop + mobile incl. rotated desks; ADR + DATABASE.md.

- [x] **T17h – Floor plan editor: create, copy and delete desks on the plan** *(deps: T17g)*
  - Owner 2026-11-26: uploaded plans often have no desks drawn, so the editor should be the main place to lay out
    desks – today desks must first be created on the area pages (single or range `A01-A20`) and only then placed.
  - "Add desk" mode: click (or drag a rectangle, T17g shape) on the plan → new desk created and placed; area
    pre-selected from the area rectangle under the click (else the selected area), code suggested as the next free code
    in that area's series (editable, unique per site). Created through the same application service as the area page
    (validation, audit, `IAccessScope`).
  - Copy/duplicate: duplicate the selected desk(s) incl. size/rotation with the next codes (fast rows of desks);
    optional "repeat in a row" (count + spacing).
  - Delete from the editor: same rule as the area page – a never-booked desk is deleted, a booked one can only be
    deactivated (bookings are never deleted); confirmation dialog. "Remove from plan" stays as a separate action.
  - Unsaved layout + created desks: decide whether desks are created immediately or with "Save layout" (one
    transaction preferred – no orphan desks if the editor is abandoned).
  - **Done when:** create/copy/delete from the editor tested (allowed/forbidden, other-site area rejected, duplicate
    code, booked desk → deactivate only, audit); GUI driven desktop + mobile; ADR updated.
  - Done 2026-11-26 (ADR-043): desk changes travel with "Save layout" (`newDesks`/`deleteDesks`/`deactivateDesks`) and
    are saved in one transaction; add mode (click = dot, drag = shape, area from the rectangle under the desk, code from
    the area's series), Copy (count/direction/spacing, Ctrl + D), Delete/Deactivate on save with undo. Tests: 148 domain,
    153 application, 407 integration (`Web/FloorPlanDeskEditingTests`).

- [x] **T17i – Floor plan editor: create areas in the editor + larger map with better zoom/pan** *(deps: T17h)*
  - Owner 2026-11-27 (first PoC test, finding): having to leave the plan editor to create an area and then come back
    is confusing; the map is too small – with ~20 desks it gets cluttered and fine adjustment is hard.
  - Areas in the editor: "Add area" in Areas mode (name + optional code series), then draw its rectangle on the plan;
    rename/deactivate from the editor too. Created with "Save layout" in the same transaction as desks (like T17h),
    through the same application service as the floor page (validation, audit, `IAccessScope`). Desks drawn inside the
    new area's rectangle go into it.
  - Larger map: editor uses the full page width/height (side panel collapsible or below on narrow screens, optional
    full-screen mode); the plan fills the available height instead of today's fixed `70vh`/card size.
  - Zoom/pan in the editor: mouse wheel zooms at the cursor without Ctrl (editor only), pan with Space + drag, middle
    mouse or right drag (left drag stays draw/move), higher max zoom, zoom level shown, "zoom to selection", optional
    mini-map/overview; keyboard `+`/`-`/`0`. Touch: pinch + two-finger pan. Booking/occupancy plan keeps its behaviour
    unless the owner wants the same there.
  - **Done when:** area create/rename in the editor tested (allowed/forbidden, other-site floor rejected, duplicate
    name, audit, one transaction with desks); editor driven in the GUI at desktop + mobile size with a dense plan
    (20+ desks): zoom at cursor, pan while zoomed, place/resize a desk precisely; ADR updated.
  - Done 2026-11-27 (ADR-045): layout JSON `newAreas` (temporary `key` → real id) + `renameAreas`, saved in the same
    transaction as desks; editor: New area, name field, area page link, wide page (`WideLayout`), window-height plan,
    hideable side panel, full screen, toolbar Save + Ctrl + S, wheel zoom at the pointer (max 16×), middle-button /
    Space pan, overview map, zoom to selection, keys + − 0 Z F; `floor-plan.js` fits the image ("contain") and pans
    with two fingers. Tests: 148 domain, 153 application, 471 integration (`Web/FloorPlanAreaEditingTests`).
  - Follow-ups (backlog): deactivate/sort areas from the editor; auto-pan while dragging a desk near the edge.
  - Owner 2026-11-27 (PoC test of T17i): clicking beside a multi-selection moved its first desk → a click on an empty
    spot now only places a desk that is not on the plan yet, otherwise it clears the selection; resizing/rotating one of
    several selected shapes now changes them all (same size change / turn, each around its own centre); undo/redo
    (Ctrl + Z / Ctrl + Y, toolbar buttons) for unsaved editor changes.

- [x] **T17j – Floor plan editor: snapping and alignment** *(deps: T17i)*
  - Owner 2026-11-27: when desks are close to each other they should snap (e.g. to stand in a row), with a checkbox to
    turn it off. Needs a proper design first – discuss with the product owner before starting:
    - What snaps: desk edges/centres to neighbouring desks (align in a row/column, edge to edge without gap), equal
      spacing, area rectangle edges, a grid? Snap distance in screen pixels (independent of zoom)?
    - Visual guides while dragging (lines showing what it aligns to); hold a modifier (Alt) to drag freely.
    - Rotated desks (snap only at 0/90/180/270°?), multi-selection drags (snap the group's bounding box?).
    - Explicit tools as well: "Align left/top/centre" and "Distribute evenly" for a selection.
    - Setting: on/off checkbox in the editor (remembered per browser), default on.
  - **Done when:** agreed behaviour implemented in `floor-plan-editor.js` with guides; GUI driven desktop + mobile on
    a dense plan; docs (ADR) updated.
  - Owner 2026-11-30: start with a **grid**; the other snap targets → T17l. Only 0/90/180/270° desks snap, a
    multi-selection by its bounding box; Align + Distribute buttons; "Snap" checkbox (default on, per browser) + Alt.
  - Done 2026-11-30 (ADR-047): toolbar "Snap" + grid size (0.25/0.5/1/2 % of plan width); moves snap the nearer bounding
    box edge (dot: centre), corner resize snaps the dragged corner, new desks/areas and placed dots snap; grid drawn while
    dragging; Align left/centre/right/top/middle/bottom + Distribute horizontally/vertically in the side panel. JS only –
    tests unchanged (155/157/487).

- [x] **T17l – Floor plan editor: snap to neighbouring desks, equal spacing and area edges** *(deps: T17j)*
  - Owner 2026-11-30 (T17j design): beyond the grid, a dragged desk should also snap to nearby desks – edges/centres in
    line (row/column), edge to edge without gap – to the same spacing as between two neighbours, and to the edges of the
    area rectangle it is in. Snap distance in screen pixels (independent of zoom); guide lines showing what it aligns to.
  - Same rules as ADR-047: only 0/90/180/270° desks, a multi-selection by its bounding box, Alt = free, the "Snap"
    toggle covers it (decide with the owner whether grid and object snapping get separate toggles).
  - **Done when:** implemented in `floor-plan-editor.js` with guides; GUI driven desktop + mobile on a dense plan; ADR-047
    extended.
  - Done 2026-12-01 (ADR-047 extension): owner chose **separate toggles** "Grid" + "Objects" (both on, remembered).
    Moves of a desk/selection snap per axis within 6 screen px to lined-up edges/centres, edge to edge, equal spacing
    (one side or centred between two) and the area's inside edges; object snap beats the grid; pink guides/gap markers.
    Resize/draw/area moves stay grid-only. JS/CSS/markup only – tests unchanged (162/161/515).

- [x] **T17k – Site access for booking: which users/groups may book on which sites** *(deps: T13, T16; ADR-046)*
  - Owner 2026-11-27: users and AD groups should be given one or more sites they can reach – normally through one or
    more AD groups, otherwise directly as a user (e.g. someone who belongs to one site through a group but sometimes
    works at another site is added there as an individual user). Today every signed-in user can book on every active
    site that has desks; roles (Site Admin/Manager, T13) only control administration.
  - Model: per site a list of **access grants** – AD group (by SID, like the role group mappings, ADR-032) or single
    user – managed by Site Admins / Global Admins on the site's Access page next to the admin roles. Every grant (user
    or group) is **until further notice** or has an **end date** (e.g. a regional sales rep travelling between
    offices: until further notice; a visit: end date). Audited. Group membership resolved through the existing
    directory service / token groups (cached like the role groups).
  - **Decided by the product owner 2026-11-27 (ADR-046):**
    1. **Closed by default:** a site without grants is bookable by nobody (except its admins) – a site a Global Admin
       has just created must not show up for everyone while it is being set up.
    2. **Hidden:** users only see the sites they can reach (most people reach exactly one – fewer mistakes); booking,
       occupancy, floor plan views and site pickers are filtered, and the booking service rejects other sites
       server-side.
    3. **Losing access – the admin chooses:** when removing a user/group grant, the admin picks whether the affected
       users' future bookings on that site are kept or cancelled. A grant can also get an end date (e.g. remove
       Jane Doe on 5 Dec): after that date she cannot book, and no booking can be made for dates after it; when
       setting the end date the admin makes the same keep/cancel choice for bookings after it. A user who still
       reaches the site through another grant (group or user) keeps access – only bookings no longer covered count.
    4. **Home site:** with access to exactly one site that site is the home site automatically; with several the
       user picks one (profile), default the first in the list.
  - Site Admins/Managers and Global Admins always reach the sites they manage.
  - **Rollout:** existing sites become closed when this ships → the deployment must add grants (lab: the owner's test site → the
    demo users / their testers; production: per-site AD groups). Consider a one-off "grant all current users" helper
    or a deploy note; decide when implementing (ask the owner).
  - **Done when:** allowed + forbidden tests (group grant, user grant, ended grant, booking after the end date, no grant,
    admin of the site, booking service rejects other sites, keep/cancel on removal); admin UI to add/remove grants (search
    like T13); booking pages filtered; ADR + DATABASE.md (migration) updated; GUI driven desktop + mobile; demo users
    covered (demo users have no AD groups – user grants only).
  - Done 2026-11-27 (ADR-046): migration `SiteAccessGrants`, `SiteBookingAccessService` + page "Who can book"
    (`/Admin/Sites/{id}/BookingAccess`), claims `ob:booking_site`, `SiteReach`/`CanBookOnSite` in booking queries and
    `BookingService` (`AccessEnded` violation, date picker capped at the last day), profile home site picker
    (`ProfileService`). Tests: 155 domain, 157 application, 487 integration (`Bookings/SiteAccessTests`,
    `Web/SiteAccessPageTests`). Rollout: existing sites are closed until grants are added (lab: add the demo users
    to the owner's test site right after deploying).

- [x] **T17m – Book on behalf of others and for external guests** *(deps: T17k, T16; ADR-048)*
  - Owner 2026-12-01: Site Managers ("power users"), Site Admins and Global Admins must be able to book in someone
    else's name and, when needed, several desks on the same day at the same time – e.g. an external visitor who needs
    a desk but is not in the domain. `BookingService` already accepts `ForUserId` for managers (ADR-033) – there is no UI
    and no way to book for a person without an account.
  - **Decided by the product owner 2026-12-01 (ADR-048):**
    1. **Guest = free text + host:** a guest booking stores the guest's name (+ optional company/note) and an internal
       **host** who is responsible (default: the person booking). No guest register.
    2. **Several desks only through guests:** an internal person still has at most one desk at a time; a manager can
       book any number of guest desks on the same day with themselves (or another user) as host.
    3. **Policy yes, quota no:** slots, days ahead, weekends etc. apply as usual; guest bookings do not count towards the
       host's `MaxActiveBookingsPerUser`. Booking for an internal colleague counts towards the colleague's quota (as today).
    4. **Display "Guest: name"** following the site's "show who booked" setting (ADR-036); admins/managers of the site
       always see the guest name and the host.
  - Scope:
    - Domain/DB: `bookings.guest_name` (+ `guest_company`/note, nullable, length-limited); `user_id` = host. Change the
      `user_id` overlap exclusion constraint to apply only when `guest_name IS NULL` (desk constraint unchanged).
      Migration + DATABASE.md.
    - `BookingService`: `CreateBookingInput` gets an optional guest part; only `CanManageSite` may create guest
      bookings or book for others (forbidden tests); host must be an active user; guest bookings skip the user overlap
      pre-check and the quota; reschedule keeps the guest. Outbox payload: add `isGuest` (no guest name).
    - UI: for managers of the site the booking dialog gets "Book for: Me / Colleague (user search like T13) / Guest
      (name, company, host)". Booking for a colleague shows the colleague's own overlap/quota errors.
    - Display: grid, floor plan, desk dialog and occupancy show "Guest: name"; My bookings of the host lists guest
      bookings marked as guest (host may cancel/reschedule as owner, cutoff applies).
    - Logging/audit: never log the guest name in message templates (booking id only); audit stores the change as usual.
  - Open (decide when implementing, ask the owner if unclear): retention of guest names (anonymise after N days? → T20),
    whether managers need a list of all bookings on their site to cancel bookings they made for colleagues (else new task).
  - **Done when:** allowed + forbidden tests (user books for other/guest → Forbidden; Site Manager/Site Admin/Global Admin
    of the site allowed; other site's manager forbidden; several guest desks same slot OK; same internal user twice →
    conflict both at pre-check and DB constraint; guest not counted in quota; policy still applies); UI driven desktop +
    mobile; ADR-048, DATABASE.md, ARCHITECTURE as needed.
  - Done 2026-12-01 (ADR-048): migration `GuestBookings`, `Booking.CreateForGuest`, `BookingService` guest/colleague
    rules, `IBookingUserLookup` + `?handler=Users`, "Book for" in the booking dialog, "Guest: name" in grid/plan/occupancy,
    guest badge in My bookings. Tests: 162 domain, 161 application, 515 integration (`Bookings/GuestBookingTests`,
    `Web/GuestBookingPageTests`). Guest bookings are not cancelled when the host loses site access.

- [x] **T17n – Site bookings and site users for admins/managers** *(deps: T17m, T17k; ADR-049)*
  - Owner 2026-12-01: Site Admins, Global Admins and Site Managers ("power users" = Site Manager, ADR-032) must see all
    bookings and users of their sites in a list. Found in T17m: bookings made for colleagues/guests with another host
    can otherwise only be found on the floor.
  - **Decided by the product owner 2026-12-01 (ADR-049):**
    1. **Bookings list per site** (`/Admin/Sites/{id}/Bookings` or a "Bookings" admin entry with a site picker): filter
       by date range (default today + 7 days), floor, status (active / cancelled / all) and a search on person or guest
       name; columns date/time (site local), desk, floor/area, booked for (user or "Guest: name (company)"), host, booked
       by, status. Paged. **Cancel and move** from the list for every booking on sites the viewer manages (uses
       `BookingService` – managers are not bound by the cutoff; move = same rules as reschedule, target desk on a managed
       site).
    2. **Users who can book on the site:** everyone who reaches the site through a group grant, a user grant or a role,
       with how (group / own grant until X / role), number of upcoming bookings on the site, last seen; clicking a user
       shows their bookings in the list above (filtered). Site Managers see it for their sites too (read only).
  - Scope/rules: every query through `IAccessScope` (`WhereManageable` / `CanManageSite`), site id from the route checked
    against the DB; Site Managers allowed (unlike `/Admin/Users`). Group members: resolved from the directory for group
    grants – only users who signed in once exist in the app; when the directory cannot be reached show the users known
    from sign-in data with a warning (decide details when implementing). Guest names visible to managers (ADR-048).
  - **Done when:** allowed + forbidden tests (Site Manager/Site Admin of the site, Global Admin allowed; manager of
    another site and regular user forbidden – also for cancel/move posts); filters/paging tests; GUI desktop + mobile;
    ADR-049 updated with implementation notes.
  - Done 2026-12-01 (ADR-049): `ISiteBookingsQueries`, `ISiteUsersQueries`, `IDirectoryService.GetGroupMemberSidsAsync`
    (AD: LDAP in-chain + primaryGroupID), pages `/Admin/Bookings` + `/Admin/Bookings/People`, move via the reschedule
    page with `returnUrl`. Tests: 162 domain, 161 application, 531 integration (`Bookings/SiteBookingsQueryTests`,
    `Web/SiteBookingsPageTests`). AD member lookup verified in the lab 2026-12-01 (nested group, Domain Users as
    primary group, configured Global Admin group). Follow-up: cache group members if the people page gets slow (T25).

- [x] **T17o – Find a colleague** *(deps: T17n optional, T17k; ADR-049)*
  - Owner 2026-12-01: everyone can search for a colleague's name to see whether and which desk they have booked –
    only where names are visible for the site (`show_booked_by`, ADR-036) and only on sites the searcher reaches.
  - **Decided (ADR-049):** both a **"Find colleague" page** in the main menu (search by name, the person's bookings for
    the next 14 days: site, floor, desk, time, link to the floor plan) **and** a highlight on the floor plan/grid when
    following that link (`?highlight={deskId}` or similar). **Internal colleagues only – guests are not searchable**
    (managers find guests in the T17n list). Managers of a site also find people on sites that hide names (their usual
    right to see names there).
  - Privacy: only active users; no username/e-mail shown, display name only; minimum 2 characters; rate limit or
    result cap (e.g. 20 people). Own bookings always found.
  - **Done when:** tests for visible site, hidden site (not found), unreachable site (not found), manager of a hiding
    site (found), guests not returned; highlight on plan + grid; GUI desktop + mobile.
  - Done 2026-12-01 (ADR-049): `IColleagueFinder`, page `/Colleagues` ("Find colleague" in the main menu), booking page
    `?highlight={deskId}` (plan + grid, plan zooms to the desk). Display name search only, cap 20 people, 14 days.
    Tests: 162 domain, 161 application, 541 integration (`Bookings/ColleagueFinderTests`, `Web/FindColleaguePageTests`,
    `FloorPlanTests` highlight).

- [x] **T17p – Booking conveniences: cancel several, day arrows, book several days** *(deps: T16, T17m; ADR-050)*
  - Owner 2026-12-01 (tester feedback): checkboxes on "My bookings" to cancel several bookings at once; previous/next
    day arrows on "Book a desk" like on the occupancy page; "Book more than one day" in the booking dialog with one
    checkbox per day up to the last bookable day.
  - Done 2026-12-01 (ADR-050): `GetDeskDaysAsync` (max 56 days, status per day), `?handler=DeskDays`, `Dates` on the
    book form (one booking per day, partial success reported), day arrows (`DayRoute`), `CancelSelected` on My bookings
    (dialog / inline confirmation). No migration.

## PoC milestone – external test with colleagues

> Scope agreed with the product owner (2026-11-25): the PoC test starts only when the basics work end to end –
> admin can place desks on a floor plan (T11, T17b) and a user can pick and book a desk (T14–T16). **Backend first.**
> The test runs on one **agreed commit** (git tag `poc-test-N`, chosen together), may be repeated after fixes found by
> the test group, and the demo login is archived when the PoC tests are over (ADR-023).

- [x] **T17c – Demo login for the external PoC test (Cloudflare tunnel)** *(deps: T08b, T16, T17b)*
  - Temporary forms login `/templogin` in parallel with Windows Authentication (ADR-023): a few **local demo accounts**
    (user, site admin, global admin) with long random passwords, stored as password hashes in server configuration
    (never in git, never AD credentials); each maps to a fictional SID so provisioning/roles work unchanged.
  - Off by default: `DemoLogin:Enabled` + `DemoLogin:ExpiresAt` (auto-off after the date); only answers on the configured
    demo host name, where unauthenticated requests are redirected to `/templogin` instead of the Negotiate challenge.
  - Cookie auth scheme in the policy-scheme selector; forwarded headers for the tunnel (HTTPS scheme, secure cookie);
    rate limiting on the login POST, antiforgery, "Demo login" banner + sign-out, logging of successful/failed logins.
  - Cloudflare Tunnel (cloudflared) only to OfficeBooking's own IIS site + **Cloudflare Access** (e-mail one-time PIN,
    invited addresses only) in front; setup notes in `.local/` (host names, accounts) and a generic how-to in docs.
  - **Done when:** tests cover valid/invalid password, disabled, expired, wrong host; demo reachable through the tunnel
    from an outside browser; Windows login on the internal host unaffected.
  - Done 2026-11-26 (ADR-044): no Cloudflare account/domain → **quick tunnel** (`*.trycloudflare.com`, new address per
    start) **without Cloudflare Access**; demo settings in a separate `appsettings.DemoLogin.json`; scripts
    `deploy/New-DemoLoginAccount.ps1`, `Set-DemoLogin.ps1`, `DemoTunnel.ps1`; how-to `docs/DEMO-LOGIN.md`. cloudflared
    isolated (loopback-only IIS binding, firewall blocks private networks except DNS:53, LOCAL SERVICE). Follow-ups:
    switch to named tunnel + Access if an account becomes available; antiforgery cookie without `Secure` flag (T22).

- [x] **T17d – PoC test round(s)** *(deps: T17c)* – superseded 2026-12-03
  - The test ran informally instead of in tagged rounds: the lab has been reachable through the quick tunnel since
    2026-11-26, each new version was deployed continuously (no `poc-test-N` tags) and findings became tasks directly.
    The test is still running (product owner 2026-12-03); the teardown moved to **T50**.

## Phase 4 – Operations

- [x] **T18 – System Logs portal** *(deps: T08, T07)*
  - Admin page: filters (user, date range, severity, site, module, text), server-side paging, detail view
    with exception + stack trace, correlation-id link to related entries. SiteAdmin sees only own site.
  - **Done when:** GUI tested with generated log data; filters covered by integration tests.
  - Done 2026-11-26 (ADR-037): `ISystemLogQueries` (Application/Admin/Logs), `/Admin/Logs` (filters user, UTC dates, minimum
    level, site / no site, module, text, correlation id; 50 per page) + `/Admin/Logs/Details/{id}` (exception, stack trace,
    properties, same-request entries). Site Admins see only their sites' entries; Site Managers no access.
    Tests: 97 domain, 109 application, 317 integration. GUI driven desktop + mobile with generated log rows.
  - Follow-ups: T19 can link audit entries to `/Admin/Logs?cid=…`; revisit `COUNT(*)` paging on very large tables (T25);
    the filter form submits empty fields (long URLs) – cosmetic.

- [x] **T19 – Audit log viewer** *(deps: T09, T07)*
  - Filter by entity type, user, date, site; diff view old/new values; link from desk/booking detail.
  - Done 2026-11-26 (ADR-039): `IAuditQueries` (Application/Admin/Audit, `AuditValues` diff), `/Admin/Audit` (filters type,
    entity id, action, user, site / no site, UTC dates, correlation id; 50 per page) + `/Admin/Audit/Details/{id}` (before/after
    table, same-request changes, link to system logs). "History" links (`_AuditHistoryLink`) on site/building/floor/area/desk
    pages and per booking in the occupancy view (Site/Global Admins only; Site Managers no access).
    Tests: 116 domain, 153 application, 373 integration. GUI driven desktop + mobile on the dev data.
  - Follow-ups: no booking detail page exists – booking history is reached from occupancy or the audit list; maybe let
    Site Managers see location/booking history of their sites (owner decision); jsonb reorders keys (diff rows not in
    entity property order) – cosmetic.

- [x] **T20 – Retention & system settings** *(deps: T08, T09)*
  - Also decide with the owner: anonymise guest names (`bookings.guest_name/guest_company`, ADR-048) after N days.
  - `app_settings` editor (GlobalAdmin): log retention days, audit retention days, file log retention.
  - `RetentionCleanupJob` hosted service (daily, batched deletes), logs its own run.
  - **Done when:** test proves old rows deleted, recent kept.
  - Done 2026-12-01 (ADR-051): owner chose anonymising guest name/company N days (default 90) after the booking ends.
    `/Admin/Settings` (4 retention periods, defaults in code, "Run cleanup now"), `IRetentionCleanupService` +
    `RetentionCleanupJob`, `LogFileCleaner`, audit action `GuestAnonymized` without old values. No migration.
    Tests: 164 domain, 174 application, 569 integration (`Maintenance/RetentionCleanupTests`, `Web/SystemSettingsPageTests`).
  - Follow-ups: T24 needs no default `app_settings` rows (defaults in code); T25 may add a partial index for the guest
    anonymisation query if slow.

- [x] **T21 – Admin dashboard** *(deps: T14, T07)*
  - KPIs: bookings (period), most used desks, most active users, occupancy %, site utilization; date-range
    + site filter (scoped); Chart.js vendored.
  - **Done when:** numbers verified against seeded data by integration test; GUI reviewed.
  - Done 2026-12-01 (ADR-052): `/Admin/Dashboard` for managers/admins; open days follow the site policy (weekends).
    Follow-up: measure a 366-day period on a large site in T25 (in-memory aggregation).

## Phase 4b – Role model v2: Power User, Site Manager, Group Manager (ADR-053)

- [x] **T26 – Power User role + Site Manager without location admin** *(deps: T13, T17n, T21; ADR-053)*
  - New per-site role `PowerUser` (users + AD groups, like Site Manager): book for anyone/guests on the site, always see
    names, cancel/move, Site bookings + People lists, dashboard (overview).
  - Site Manager loses location administration (buildings, floors, areas, desks, floor plan editor, tags) → Site Admin
    only. Split `IAccessScope.CanManageSite`/`WhereManageable` into a booking-management check (Power User, Site Manager,
    Site Admin, Global Admin) and a location-administration check (Site Admin, Global Admin); review every caller.
  - Site Access page: assign Power User (and Site Manager as today); admin menu/start page per role.
  - Update ARCHITECTURE/SECURITY role sections (SECURITY.md §roles), REQUIREMENTS already updated.
  - **Done when:** allowed + forbidden tests per role for locations, bookings for others/guests, lists, dashboard;
    existing Site Manager tests adjusted (location pages now 403); GUI desktop + mobile per role.
  - Done 2026-12-01 (ADR-053 implementation note): `AppRole.PowerUser`, migration `PowerUserRole`, claim
    `ob:power_user_site`, `CanManageBookings` / `CanAdministerLocations` (`CanManageSite` removed), whole `/Admin/Sites`
    folder Site Admin+, admin menu group "Bookings". Highest site role wins when AD groups give several.
    Tests: 166 domain, 181 application, 594 integration (booking-role tests run for Site Manager AND Power User).
  - Follow-up for T27: `/Admin/Sites` is now Site Admin only – the team pages for Site Managers need their own folder
    (e.g. `/Admin/Teams`) or a page-level exception.

- [x] **T27 – Teams and the Group Manager** *(deps: T26; ADR-053)*
  - Domain/DB: team (site, Group Manager user, name optional) + members (user or AD group by SID), audited; migration +
    DATABASE.md. Managed by Site Admins, Site Managers of the site and Global Admins (`/Admin/Sites/{id}/Teams`, user/group
    search like T13). Decide (ask the owner): Group Manager combinable with another site role? booking for a team member
    without site access?
  - Resolver/claims: team member ids per site for Group Managers (group members via the directory, cached like ADR-032).
  - Group Manager rights: book for team members + guests on the site, cancel/move team bookings and the guests they
    host/booked, see names of team + own guests only (`BookedByVisibility`), Site bookings/People lists filtered to the team.
  - **Several teams:** a user may be in several teams on a site – clearly shown ("member of n teams" + names) on the team
    page, People list, user detail and the Group Manager's views.
  - **Done when:** allowed + forbidden tests (team member vs. non-member, other site, AD group member, multi-team user,
    name visibility on a hiding site); GUI desktop + mobile.
  - Done 2026-12-01 (ADR-053 answers + implementation note): owner chose Group Manager = team ownership (combines with
    roles), booking for members without site access allowed, several teams per manager / one manager per team.
    Migration `Teams`, `ITeamMembership`, `ITeamAdminService`, pages `/Admin/Teams` + `/Admin/Teams/{id}`, claims
    `ob:team_site`/`ob:team_member`. Tests: 171 domain, 188 application, 610 integration (`Bookings/TeamBookingTests`,
    `Web/TeamPagesTests`, `Security/TeamAccessRulesTests`, `Users/TeamTests`).
  - Follow-ups: T28 team statistics use `ITeamMembership`; T25 – a Group Manager with very large AD groups carries one
    claim per member (measure; switch to a per-request lookup if needed) and the team page resolves groups on every load.

- [x] **T28 – Attendance statistics for teams and sites** *(deps: T27, T21; ADR-053)*
  - Attendance = booked days on the site's open days (ADR-052 rules), per person and month/period.
  - Group Manager: own team(s) – per member, team average, trend per month, people with few/no booked days.
  - Site Manager / Site Admin / Global Admin: per person and per team for the whole site; site totals count a person
    once. Power User: overview dashboard only (T21).
  - **Done when:** numbers verified against seeded data (incl. multi-team users, AD group members, closed days); scope
    tests per role; GUI desktop + mobile.
  - Done 2026-12-01 (ADR-054): `IAttendanceQueries` + page `/Admin/Attendance` (menu "Attendance", link on the team
    page), `CanSeeSiteAttendance` / `WhereTeamsManageable`, admin menu entries can be shown to Group Managers below the
    entry's level (`AdminSection.ForGroupManagers`). Tests: `Admin/AttendancePeriodTests`, `Bookings/AttendanceQueryTests`,
    `Web/AttendancePageTests`. Owner to confirm the ADR-054 choices (who is listed site-wide, "few" = under 20 %,
    whole-month default period).

- [x] **T29 – Monthly report export (PDF + CSV)** *(deps: T28; discuss scope with the owner first)*
  - Agree with the owner: contents per role (Power User, Group Manager, Site Manager, Site Admin, Global Admin), PDF
    library (vendored/licence, server-side), scheduled e-mail or download only, personal data in exports (GDPR).
  - Done 2026-12-01 (ADR-055): owner chose contents = page rights, name + username in files, no data sent
    automatically. Revised the same day: no PDF library (PDFsharp is AGPL from 6.5) – printable report page
    `/Admin/Reports/View` (browser print / save as PDF, audited `ReportViewed`) + CSV downloads (`ReportExported`);
    Power Users see no names in statistics (dashboard "most active users" hidden too). `IMonthlyReportService` +
    `MonthlyReportCsv`, picker `/Admin/Reports`. Tests: `MonthlyReportCsvTests`, `Reports/MonthlyReportServiceTests`,
    `Web/MonthlyReportPageTests`.

- [x] **T30 – Scheduled e-mail of the monthly report** *(deps: T29; ADR-055 "prepared for"; discuss with the owner first)*
  - Owner decided (ADR-055): the e-mail contains only a **link** to `/Admin/Reports/View?site=&month=` – no data, no
    attachment; rights are checked and the view audited when the link is opened.
  - Agree: SMTP (server, auth, sender), recipients per role/site (opt-in?), schedule/time zone.
  - Job: per recipient and site the sites they may open a report for (`IMonthlyReportService.ListSitesAsync` logic for
    that user); log per send; retries; config section; DEPLOYMENT.md.
  - Done 2026-12-01 (ADR-056): owner chose SMTP in configuration, opt-in per site by the user, first open day 07:00
    site time, one e-mail per recipient. Opt-in card on `/Admin/Reports`; `IReportSubscriptionService`,
    `IReportMailService` + `ReportMailJob`, `SmtpEmailSender` (MailKit 4.18.2); migration `ReportMail`
    (`report_subscriptions`, `report_mail_deliveries`); `docs/DEPLOYMENT.md` started. Tests: `ReportMailScheduleTests`,
    `Reports/ReportMailServiceTests`, `Reports/SmtpEmailSenderTests`, `Web/MonthlyReportPageTests` (opt-in), start-up check.
  - Server settings in the optional `config\appsettings.Email.json` (installer never rewrites it), template
    `deploy/appsettings.Email.example.json`, full SMTP guide in `docs/DEPLOYMENT.md` (owner: no real SMTP details – the
    repository may become public).
  - Follow-ups: retention of old `report_mail_deliveries` rows (e.g. > 13 months) in the T20 cleanup; T24 merges
    `docs/DEPLOYMENT.md` into the full guide; "Send test e-mail" for Global Admins – done
    (T30b: card "E-mail (SMTP)" on System settings).

## Phase 5 – Hardening & deployment

- [x] **T22 – Security hardening** *(deps: T15)*
  - Security headers/CSP (`/Dev/StyleGuide` swatches and floor plan markers/areas use inline `style`; all assets incl. icon font are local), HSTS, remove server headers, review antiforgery, vulnerable packages scan,
    walk SECURITY.md checklist; fix findings. Antiforgery cookie: `SecurePolicy=Always` (found in T17c – it has no
    `Secure` flag today).
  - Done 2026-12-01 (ADR-057): `SecurityHeaders` (CSP without `unsafe-inline`, nosniff, X-Frame-Options DENY, Referrer-,
    Permissions-, COOP/CORP headers on every response incl. error pages; HSTS 365 days), inline `style` → `data-ob-style`
    applied by `site.js`, antiforgery cookie Secure/HttpOnly/Strict, Kestrel without `Server`, `web.config` removes IIS
    `Server`/`X-Powered-By`. No vulnerable NuGet or vendored front-end packages. Tests: `Web/SecurityHeadersTests`
    (headers, HSTS, cookie, view scan); integration tests now run over `https://localhost`.
  - Follow-ups: verify the IIS headers on the lab at the next deployment (T24); .NET 11 package majors available (not taken).

- [x] **T23 – E2E test suite (Playwright .NET)** *(deps: T16, T18)*
  - Tests for: book/cancel as user, forbidden admin as user, site admin scope, global admin CRUD, logs portal.
  - Runs against Testing environment with impersonation + Testcontainers DB.
  - Done: `tests/OfficeBooking.E2E.Tests` (10 tests, ~20 s, part of `dotnet test`), Kestrel + per-run certificate,
    installed Edge by default (ADR-058).
  - Follow-up (optional): run the E2E suite in CI on Linux (Playwright Chromium install step) once a pipeline exists;
    extend with more journeys (reschedule, team booking, floor plan editor) when those flows change.

- [x] **T24 – IIS deployment package & guide** *(deps: T22, T08b – reuse its scripts)*
  - Publish profile, `web.config` (Windows Auth on, anonymous off, hosting model), migration bundle script,
    `docs/DEPLOYMENT.md` (Hosting Bundle, app pool, gMSA, DB roles, AD group config, HTTPS, first-run admin).
  - DEPLOYMENT.md: protect the configuration (NTFS ACLs: admins write, app pool read), log of config-sourced admin
    groups at startup, how to recover admin access via config/bootstrap (ADR-025).
  - First-run reference data in non-dev environments: global default booking policy (default `app_settings` are not needed – defaults in code, ADR-051)
    (idempotent; dev seed currently covers Development/Testing only – found in T04).
  - Done (ADR-059): `ReferenceDataJob` (background, all environments), publish profile `IIS.pubxml`, installer
    `-AppPoolIdentity` (gMSA), `deploy/New-OfficeBookingDatabase.sql`, full `docs/DEPLOYMENT.md`. Verified locally: DB
    script + migration bundle + published app in Production with the DML-only account and a server settings file.
  - Follow-ups found: lab redeploy to exercise the installer changes (owner's go-ahead); gMSA path not exercised in the
    lab yet; shared Data Protection key store before running several servers (backlog).

- [x] **T25 – Scale & performance check** *(deps: T17, T21)*
  - Seed generator (5 sites, 2,000 desks, 5,000 users, 1 year bookings); check slow queries, add indexes,
    paging everywhere; document results.
  - Include the site people page (T17n): AD group member lookup per page view for large groups (Domain Users) – add a
    short cache if slow.
  - Done 2026-12-02 (ADR-060, docs/PERFORMANCE.md): `scripts/perf-db.ps1` + `scripts/perf/seed-large.sql` (separate DB,
    ~338k bookings, 355k audit, 1M logs), `scripts/perf/measure.ps1` (34 pages). Fixes: attendance per-person table and
    team page people paged (100), "only few or no days" filter; AD group members cached 5 min (`CachingDirectoryService`,
    `Directory:GroupMemberCacheDuration`). No new indexes needed; slowest page = dashboard all sites/366 days 0.3 s.
    Fake directory: `Directory:FakeGeneratedUsers`, `FakeGroupMemberLookupDelay`. Screenshot tool: URLs with `=` in the
    query string fixed.
  - Follow-ups: load test with concurrent users + real AD latency in the lab; SQL aggregation for the dashboard only if
    data grows ~10x.

- [x] **T31 – Branding: custom app name and logo** *(deps: T20; owner request 2026-12-02)*
  - Global Admin sets the app name (max 30 characters, 20 recommended, live character counter) and/or uploads a logo
    (PNG/JPEG/WebP, no SVG, stored in the database) on System settings; "show the name next to the logo" option.
  - The name is used everywhere: header, browser tab title, footer, printed monthly report, e-mails (subject + default
    sender name). The logo is scaled down in the header keeping its aspect ratio. No favicon (owner: later).
  - Done 2026-12-02 (ADR-061): `IBrandingProvider` (cached 1 min), `IBrandingAdminService`, table `brand_logos`
    (migration `Branding`), anonymous `GET /branding/logo`, partial `_Brand`, Branding card on `/Admin/Settings` with
    live preview + counter, header layout that gives way without overflow, shared `ImageFormatDetector`.
    `Smtp:FromName` default is now empty (= app name). Tests: 179 domain, 266 application, 690 integration, 10 E2E.
  - Follow-ups: custom favicon (owner: later); maybe a logo variant for dark backgrounds if a dark theme comes.

- [x] **T32 – Multi-day picker as a calendar** *(deps: T17p; owner request 2026-12-02)*
  - "Book more than one day" wrapped Mon–Thu on one row and Friday on the next. Owner picked mock-up "B2": a calendar
    grid (fixed weekday columns, week numbers, faded days outside the window, "1 Jan" at a month change) where every
    status has an icon + cell style + colour (never colour alone – colour-blind users), with a legend. Same colours.
  - Same markup from the server (inline confirmation, `_DeskDays`) and from `booking.js` (dialog, `?handler=DeskDays`).
  - Done 2026-12-02 (ADR-062): `Ui/DeskDayCalendar` builds the grid/legend; `?handler=DeskDays` returns it as JSON;
    `.ob-cal*` styles replace `.ob-days-list`. No migration. Tests: 179 domain, 266 application, 695 integration, 10 E2E.

- [x] **T33 – Public holidays: calendars, site link, booking warning** *(deps: T32, T26; ADR-063 – confirm details first)*
  - Global Admin: holiday calendars (entries = date + name); generate a year from built-in rules for Sweden (incl. de
    facto closed Midsummer Eve, Christmas Eve, New Year's Eve) and Germany (national + per federal state); import
    iCal/CSV for other countries; reminder when next year is missing. Audited.
  - Site Admin: link the site to a calendar, switch off single holidays for the site, add site closure days.
  - Booking: holiday = greyed cell with its own icon + name in the multi-day calendar, on the plan/grid and day
    arrows; booking it needs a confirmation (warning, not a block – ADR-063). Dashboard/attendance: closed day.
  - Tests: date rules (Easter-based dates over several years, DE states), allowed/forbidden for both roles, warning flow.
  - Done 2026-12-02 (ADR-063): migration `Holidays`; `/Admin/Holidays` (Global Admin), `/Admin/Sites/{id}/Holidays`
    (Site Admin); DE one calendar per state, English names; reminder on admin pages + opt-in e-mail.

- [x] **T34 – Flag bookings on newly added holidays for admins** *(deps: T33)*
  - When a holiday/closure day is added (or a year generated) and active bookings exist that day, show them to the
    site's admins (e.g. a notice on the site page / dashboard with a link to the site bookings list). No automatic
    cancellation, no user notification (owner 2026-12-02, may change later).
  - Done 2026-12-03 (ADR-063): `bookings.holiday_confirmed` (migration `BookingHolidayConfirmed`), only unconfirmed
    bookings are flagged (owner), notice on Administration / site Holidays / calendar page for Site + Global Admins,
    site bookings list filter "Only unconfirmed on holidays" + holiday chip + **Keep** (managers of the booking, audited).

### T35 – Automatic server updates (owner request 2026-12-03: "the less hands-on for a server admin, the better")

Goal: a server admin installs once, then updates arrive from the repository's releases with no manual steps –
backup, install, health check and rollback included. ADR-064.

- [x] **T35a – Versioned release packages built by GitHub Actions** *(deps: T24)*
  - `New-OfficeBookingPackage.ps1 -Version x.y.z` → `version.txt` (version, commit, build time) in the package **and**
    in `app\` (so the installed version is known on the server).
  - Workflow `.github/workflows/release.yml`: on a tag `vX.Y.Z` → build + tests, package on Windows, GitHub Release
    with `OfficeBooking-X.Y.Z.zip` + `.sha256`, build provenance attestation. Tagging/release how-to in DEVELOPMENT.md.
  - Done 2026-12-03: `-Version` (default: HEAD tag, else `0.0.0-dev`; also the assembly informational version),
    `ci.yml` (push to main + PRs + called by `release.yml`; all tests incl. E2E with Playwright Chromium on Linux),
    `release.yml` (tag must be in `main`, actions pinned to SHAs). Verified: package built locally with a version, both
    workflows pass `actionlint`, the full test suite passes in a Linux .NET 10 container (228 + 274 + 715 + 10 E2E with
    Chromium). Not yet run on GitHub – the first tag push is the real test (owner).
  - Done 2026-12-03: rulesets "Protect main" (no deletion, no force push) and "Protect release tags" (`refs/tags/v*`:
    create/update/delete only by repository admins). First release v1.0.0 published (de1eb20): zip + .sha256 +
    attestation verified. The first run found that building the migration bundle needed a connection string (fixed).
- [x] **T35b – Server updater `Update-OfficeBooking.ps1`** *(deps: T35a)*
  - One-time `-Configure`: stores the non-secret install parameters (`<InstallRoot>\updater\updater.json`) and the
    migration password encrypted with DPAPI (folder readable by administrators/SYSTEM only – not by the app pool).
  - Run: check the latest release (or `-PackagePath` zip for servers without internet) → download + verify SHA256 →
    stop app pool → `pg_dump` backup (retention) → snapshot `app\` → the **new** package's installer → health check.
    On failure: restore database + previous app automatically, report. Self-updates from the new package. Log file +
    Windows event log. The installer reuses the existing certificate binding when no thumbprint is given.
  - Done 2026-12-03 (ADR-064, DEPLOYMENT.md §7 rewritten): `-Configure` / update / `-CheckOnly` / `-Status` /
    `-PackagePath` / `-Version`, lock against parallel runs, exit codes 0/1/2, event IDs 1000–2003. Installer fixes
    found on the way: a re-run kept neither a gMSA identity nor a custom log path – both are kept now.
    `repository=` in `version.txt` (no hard-coded repository). Pester tests `deploy/tests` (26, in-box Pester 3.4) +
    CI job on Windows (parse all deploy scripts + Pester).
  - Verified: the backup → simulated migration → one-transaction restore SQL against PostgreSQL 17 with the production
    role model (non-superuser owner + DML role): schema, ACLs, default privileges, extension and data identical
    afterwards, the app role can write. Package expansion, status and GitHub lookups (404 messages) smoke-tested.
    **Not yet run end to end on a Windows server with IIS and the Windows pg tools** – T35d.
- [x] **T35c – Scheduled automatic updates** *(deps: T35b)*
  - `-RegisterSchedule` (scheduled task as SYSTEM, daily maintenance time), policy for unattended installs
    (default: minor + patch automatically, a major only when run by hand), `-UnregisterSchedule`, status command.
    DEPLOYMENT.md §7 rewritten around the updater.
  - Done 2026-12-03 (ADR-064): `-RegisterSchedule [-At HH:mm] [-AutomaticUpdates MinorAndPatch|PatchOnly|CheckOnly]`,
    `-UnregisterSchedule`, `-Unattended` (task `\OfficeBooking\Updater (<site>)`), `-Status` shows task + block.
    Unattended also skips an unknown installed version and a rolled-back release (`blockedTarget` in `state.json`
    until an update succeeds); event 1004. Pester: 40 tests (decision rules, state block, task definition with
    mocked `Register-ScheduledTask`). **Real task registration as SYSTEM not run yet** (needs elevation) – T35d.
- [x] **T35d – Verify the update flow in the lab** *(deps: T35c; owner's go-ahead for the lab)*
  - Install an older release, update to a newer one (scheduled + manual), force a failing update and check the rollback.
  - Needs PostgreSQL client tools on the lab's IIS server; `-PackagePath` if the lab has no route to GitHub. Check
    `VerifyFull` with the generated `trusted-roots.pem`, the event log entries and a gMSA-free re-run (identity kept).
  - Scheduled task (T35c): `-RegisterSchedule`, `Start-ScheduledTask` → runs as SYSTEM (proxy/GitHub access as the
    computer account, transcript log written), a major release is skipped with event 1004, a forced rollback blocks
    the same release on the next run, `-UnregisterSchedule`.
  - Done 2026-12-03 in the lab (WS2022, PostgreSQL 17.12 with VerifyFull, test packages 1.0.0–2.0.0 via
    `-PackagePath`, the real task against GitHub): `-Configure`, 0.0.0 → 1.0.0 → 1.0.1 by hand, 1.1.0 installed and
    2.0.0 skipped (1004) unattended as SYSTEM, probe 1.1.1 (extra migration + broken app) rolled back **with database
    restore** (migration history and tables as before), 1.1.1 then skipped unattended, 1.1.2 installed (block lifted),
    `-Force` reinstall, `-UnregisterSchedule`. Identity, log path and certificate binding kept every time.
    Bugs found and fixed: pool stop timeout 60 s < IIS `shutdownTimeLimit` 90 s (rollback failed) → wait limit + 30 s
    in installer and updater; robocopy skipped files with equal size/time (`/IS /IT /IM`, fallback without `/IM`);
    `-PackagePath` packages now kept as `packages\<version>`. Follow-up T35g (slow worker process exit).
- [x] **T35e – Version and update status in the app** *(deps: T35b)*
  - System settings shows the installed version, last update result (from the updater's state file) and whether a
    newer release exists.
  - The updater writes a status file the app pool can read (version, policy, schedule, last result, newest release) –
    `state.json` stays admin-only. Also used by T35f.
  - Done 2026-12-03 (ADR-064 T35e part): the updater writes `<InstallRoot>\config\update-status.json` (schema 1, temp
    file + move, best effort) after every run and `-Configure`/`-RegisterSchedule`/`-UnregisterSchedule`; `state.json`
    also remembers the newest GitHub release. App: `IUpdateStatusService` + `UpdaterStatusFileReader`
    (`Updater:StatusFile`, default next to the server settings file), card "Version and updates" on System settings
    (running version + commit, "X.Y.Z available", policy/schedule, last run, block, stale > 50 h, unreadable file).
    Local builds are `0.0.0-dev`. Pester 47, new unit + integration tests.
  - Verified in the lab 2026-12-03 with the first real update: release v1.0.0 installed, then v1.1.0 from GitHub by
    the updater (backup, migration, health); `-CheckOnly` wrote the status file (app pool: inherited read only); the
    card shows 1.1.0 for a Global Admin, 403 for user and Site Admin. The first status appears on the run after the
    update to this version (the old updater copy runs the update itself).
- [x] **T35f – Turn automatic updates off: server ceiling + Global Admin switch** *(deps: T35e; owner 2026-12-03, ADR-065)*
  - Server (ceiling, `updater.json`, `-Configure`/`-RegisterSchedule -AutomaticUpdates`): new value `Off` besides
    `MinorAndPatch`/`PatchOnly`/`CheckOnly`. `CheckOnly`/`Off` → nothing is installed unattended, whatever the app says.
  - App: Global Admin switch "Automatic updates" on System settings (DB setting, audited). It can only pause/turn off
    within the server ceiling, never raise it. When the server says no, the switch is disabled with "Turned off on the
    server – run the updater on the server".
  - The updater reads the switch from the database (migration account) before an unattended install – the app pool
    gets no write path to anything the SYSTEM task acts on. Skips → event 1004 with the reason.
  - Tests: allowed/forbidden (only Global Admin), decision rules (Pester), switch disabled when the ceiling forbids.
  - Done 2026-12-03 (ADR-065 implementation): `AutomaticUpdates = Off` (scheduled run does not even check, event 1005);
    app switch `Updates:AutomaticInstalls` in `app_settings` (audited) via `IAutomaticUpdateSwitchService`, buttons
    "Pause / Allow automatic updates" on System settings, "Allow" refused + disabled with `CheckOnly`/`Off`/no task.
    Updater reads the switch with the migration account only when its policy would install (read error = run fails
    before any change); paused = event 1004. Pester 51, unit + integration tests. **Not run on IIS yet** – the lab
    gets it with the next release (its 1.1.0 updater copy does not know the switch; the new copy is used from the
    run after the update).
- [x] **T35g – App pool stop takes up to `shutdownTimeLimit` (90 s)** *(found in T35d)*
  - In the lab, ANCM logs "Application has shutdown" 1–6 s after `Stop-WebAppPool`, but w3wp only exits when WAS kills
    it at the 90 s limit (System event 5013) – adds up to 1.5 min downtime per update/recycle. Find what keeps the
    process alive (foreground thread? sink? Negotiate/LDAP?) – reproduce with a local IIS or a dump of the lingering
    w3wp. Workaround in place: the installer/updater wait `shutdownTimeLimit + 30 s`.
  - Done 2026-12-03 (ADR-066): reproduced in the lab – one idle keep-alive connection (Invoke-WebRequest in the same
    process, e.g. the installer's health check inside the updater; or a browser/the tunnel) keeps w3wp until the limit
    (90 s, 5013/5138); closed connection = 2.5 s. Not the app (ANCM 1033 after ~1 s = Main returned). Updater + installer
    now end the pool's lingering w3wp once 1033 for the site is 2 s old, read `shutdownTimeLimit` BEFORE the stop (the
    `IIS:\AppPools` item blocks while the pool stops) and use `-DisableKeepAlive` for health checks. Lab: stop 90 s ->
    3–4 s, no WAS error events. Pester 57.

### T36 – Internal penetration test (owner request 2026-12-04, ADR-067, plan: docs/PENTEST.md)

Scope, rules of engagement and test catalogue in [docs/PENTEST.md](docs/PENTEST.md). Findings only in the git-ignored
`.local/pentest/` until fixed. Every confirmed finding of Medium or higher becomes its own fix task with a regression test.

- [x] **T36a – Pentest environment and tooling** *(deps: T35g)*
  - `scripts/pentest-env.ps1 up|reset|down`: database `officebooking_pentest` in the dev container, seeded with
    fictional data covering every role on two sites (different time zones), a closed site, teams, guests, holidays,
    floor plans. Target A = Testing + impersonation, target B = Production + server settings file + DML-only app role
    (`deploy/New-OfficeBookingDatabase.sql`) + demo login on `pentest.localhost` with fictional accounts.
  - Tools: ZAP (`zaproxy/zap-stable`), `testssl.sh` (Docker), `nmap` (installed); versions recorded.
  - `.local/pentest/findings.md` template (PT-nnn, risk, target, repro, evidence, status).
  - Done 2026-12-04: `scripts/pentest-env.ps1 up|down|reset|status` (one Release publish, A :7443, B :7444, state in
    `.local/pentest/`), `scripts/pentest/seed-pentest.sql` (users per role incl. deactivated/no-grant, team, guest,
    closed Site Gamma, user-level grants, bookings). B: DB + roles from the deployment script, migrated as the owner,
    data copied from A, demo accounts with A's SIDs. Verified: role smoke matrix on A, B ignores the impersonation
    header (401), `/Dev/Impersonate` 404, `/templogin` 404 on 127.0.0.1 and 200 on the demo host, demo login as Global
    Admin, demo cookie not accepted on other host names; containers reach both targets; ZAP 2.17.1 authenticated
    baseline (as test.user1) and testssl.sh 3.2.5 run. Not seeded: floor plan images, holiday entries (upload/create
    them through the app in T36d – that is part of the test).
- [x] **T36b – Inventory, automated scans, configuration checks** *(deps: T36a)* – PENTEST.md §5.1–5.2, §6.6.
  - Endpoint inventory from code (page × handler × verb × policy) vs ZAP spider per role; ZAP active scan on A;
    headers/error leakage/`/health` on A and B; package + vendored library advisories.
  - Done 2026-12-04: `EndpointInventoryTests` (inventory as Markdown via `OB_ENDPOINT_INVENTORY`, pins the anonymous
    and antiforgery-exempt endpoints), `scripts/pentest/zap-scan.ps1` (baseline/active per impersonated user).
    ZAP active scans as User, Site Admin, Global Admin: nothing above Low. NuGet + vendored libraries: no advisories.
    Results (Low/Info only) in `.local/pentest/findings.md`. Scan coverage limited by slow DB round trips (T36b1):
    the spider did not reach the `/Admin/Sites/*` detail/edit pages, floor plan pages and `/Admin/Holidays/Calendar`
    – T36c's scripted matrix must cover every route of the inventory.
- [x] **T36b1 – Fast database path for the pentest targets** *(deps: T36b; before T36d's race tests)*
  - Docker Desktop's proxy for ports bound to `127.0.0.1` adds ~300 ms (sometimes 0.9–2 s) to ~20 % of round trips
    on this dev machine (a `0.0.0.0` port is not affected; Docker Desktop restart did not help). Pages on targets A/B
    take 1–15 s and parallel load hits Npgsql's connect timeout. Options: WSL networking mode / Docker Desktop
    update, a `[::1]` binding, or running the targets in a container on the DB's network. Never bind the DB to
    `0.0.0.0`.
  - Done 2026-12-05 (ADR-068): `[::1]`/`127.0.0.2` bindings are just as slow, and plain TCP loopback between Windows
    processes also loses packets – so no TCP at all: `scripts/pentest/db-relay.ps1` (Unix domain socket in
    `.local/pentest/run/` → `docker exec … nc <container ip> 5432`), started/stopped by `pentest-env.ps1`
    (`-DbPath Direct` = old path). `scripts/pentest/measure-target.ps1`. Target A: sequential p50 3.4 s → 13 ms,
    60 parallel 28 s with 500s → ~0.1 s (warm pool; first cold burst ~20 s, no errors). B verified via demo login.
- [x] **T36c – Authorization and IDOR** *(deps: T36b)* – PENTEST.md §6.1.
  - Scripted role × endpoint matrix (own/other site, all roles incl. deactivated/unprovisioned), id tampering,
    overposting, role-grant escalation, read-path scoping (logs, audit, attendance, reports, floor plans).
  - Done 2026-12-05: `scripts/pentest/authz-matrix.ps1` (+ `-Setup` fixtures), `authz-targeted.ps1`,
    `authz-target-b.ps1`, helpers `PentestHttp.psm1` (PENTEST.md §5). Every inventory route (GET) and every POST
    handler as 14 actors (2909 requests), 44 targeted checks with database verification, 5 checks on target B.
    Nothing above Low; findings in `.local/pentest/findings.md` → T36g.
    Gotchas for later scripts (short query names, row versions, TempData, claim-bound antiforgery tokens) are in the
    findings file's harness notes.
- [x] **T36d – Business logic, injection and files** *(deps: T36b)* – PENTEST.md §6.2–6.4.
  - Booking rule bypass, parallel-booking races, stored XSS in every free-text field, dashboard JSON breakout, CSV and
    e-mail header injection, upload polyglots/bombs, iCal/CSV import abuse.
  - Done 2026-12-05: `scripts/pentest/logic-races.ps1` (booking rules via direct POST, parallel bookings/moves/cancels,
    policy/settings ranges – 35 checks), `injection.ps1` (marker stored through every free-text field incl. imports,
    guests and directory names, crawl of every reachable page as 8 roles; reflected XSS, SQL metacharacters, CSP, CSV
    formulas, log forging), `files.ps1` (upload types/polyglots/bombs/limits, image and logo serving, import abuse,
    NUL bytes – 55 checks); `PentestHttp.psm1` gained `Invoke-ObParallel`, `Get-ObForms`, `Submit-ObForm`.
    Races and rules held everywhere, no stored/reflected XSS, no SQL injection. Nothing above Low; findings in
    `.local/pentest/findings.md` → T36g.
- [x] **T36e – Authentication and session incl. demo login** *(deps: T36a)* – PENTEST.md §6.5, target B only.
  - Impersonation/`/Dev` absent in Production, demo login brute force + `X-Forwarded-For` rate-limit bypass + Host
    spoofing + expiry, open redirects, antiforgery on every POST.
  - Done 2026-12-05: `scripts/pentest/auth-session.ps1` (47 checks on target B; configurations B lacks run as a
    short-lived extra instance on :7445 – Production start refusals, bootstrap Global Admin entry, expired demo),
    integration tests for the rate limiter behind/without the loopback proxy (`DemoLoginTests`). Antiforgery held on
    all 115 POST handlers, no open redirect, no session fixation. Findings (Low/Info) in `.local/pentest/findings.md`
    → T36g; one item needs the lab window (T36f, tunnel binding – PENTEST.md §6.7).
- [x] **T36f – Lab window** *(deps: T36c, T36d, T36e; **owner's go-ahead and time window first** – PoC users on the
  tunnel may notice)* – PENTEST.md §6.7.
  - TLS/headers via IIS, Kerberos vs NTLM, matrix spot-check with `ob-*` users, NTFS ACLs (config, logs, updater),
    DB role privileges, tunnel passive checks, authentication schemes on the tunnel's loopback binding (from the
    server). Only OfficeBooking resources; nothing of the other project.
  - Done 2026-12-06 (owner's weekend window, lab on v1.2.0, read-only or rolled-back checks, no restarts): testssl,
    headers via IIS, Kerberos check (event log), 150-request role matrix through IIS + AD (all as expected),
    unprovisioned/disabled AD user (new test account), NTFS ACLs + updater task, app DB role (DDL/file/program/other
    databases/non-TLS refused), passive tunnel check, tunnel binding probed from the server. Results and new findings
    (one Medium, Low/Info hardening items in IIS/TLS/DB grants) in `.local/pentest/findings.md` → T36g.
- [x] **T36g – Report, fix tasks, retest** *(deps: T36f)*
  - Rate findings, add fix tasks (Medium+ one each, Low/Info as one hardening task), retest fixed ones, write the
    summary in PENTEST.md §9 (no details of open issues), update SECURITY.md where a rule was missing.
  - Owner decision 2026-12-06 → new ADR in DECISIONS.md: supported deployment is **internal network only with Windows
    (AD) authentication**; the app must never be reachable directly from the internet with Windows authentication on.
    State the rule in DEPLOYMENT.md + SECURITY.md. The demo tunnel (PoC and future feature tests) must reach an IIS
    site without Windows authentication (fix for the tunnel finding). We do not build an alternative login ourselves
    (see backlog: pluggable authentication).
  - Done 2026-12-06: 23 findings rated (Medium 1, Low 9, Info 13, nothing High/Critical); ADR-069 (deployment
    scope) in DECISIONS.md, rule in DEPLOYMENT.md §1 + SECURITY.md §2; PENTEST.md §9 summary (no details of open
    items); fix tasks T36h–T36j below. Nothing fixed yet → retests happen in the fix tasks, which also add their
    rule to SECURITY.md and a row to PENTEST.md §9 "Fixed findings". Accepted without change: PT-008, PT-017.
- [x] **T36h – Demo tunnel on its own anonymous-only IIS site (PT-015, PT-018)** *(deps: T36g; lab part needs the
  owner's window)*
  - Details and fix options in `.local/pentest/findings.md` (git-ignored – do not copy into tracked files before the fix
    is live). ADR-069 point 2.
  - `deploy/DemoTunnel.ps1`: separate IIS site + app pool for the loopback binding, anonymous authentication only,
    custom error mode; the intranet site keeps Windows authentication and loses the loopback binding. Same app files
    and config (demo login stays host-bound). Update DEMO-LOGIN.md + SECURITY.md §2.
  - App side (defence in depth for Kestrel): see the findings register; integration test on the demo host.
  - Lab: switch the running tunnel over, retest from the server (same checks as T36f, no requests through the
    tunnel); PENTEST.md §9 row.
  - **Done 2026-12-07** (ADR-070): site + pool `OfficeBooking-Demo` on the same app folder, `DemoLogin:DedicatedSite`
    (no Negotiate), `DemoHostGuardMiddleware` (Windows auth header on a demo host → 400), install/update scripts handle
    sibling pools. Lab runs pre-release 1.2.1-t36h; tunnel switched without a new URL; PT-015 + PT-018 retested fixed.
  - Follow-up: the lab runs a local pre-release until the next real release (1.2.1/1.3.0) – the nightly updater then
    installs it as usual (it handles the demo pool via the sibling-site logic – check the first such run).
- [x] **T36i – App hardening from the pentest (Low/Info)** *(deps: T36g)*
  - Findings PT-001, PT-002, PT-003, PT-004, PT-005, PT-006, PT-007, PT-009, PT-010, PT-011, PT-012, PT-013, PT-014,
    PT-016, PT-023 – details, fix ideas and regression tests in `.local/pentest/findings.md`.
  - One regression test per item; retest with the T36 scripts on targets A/B; add missing rules to SECURITY.md and
    rows to PENTEST.md §9.
  - **Done 2026-12-07** (ADR-071): `RequestHardening` (GET/HEAD/POST only, `%00` → 400, static fallback error page),
    `no-store` default, TempData cookie flags, version for signed-in users only, `AntiforgeryFailureMarker` ("Page
    expired", oversized upload → 413), status code from route data, `ControlCharacterEscapingEnricher`, floor plans
    ≤ 40 MP, demo dummy hash cost, scoped name in the site bookings user filter, malformed Negotiate → 400,
    jQuery Validation 1.22.1. Retest on targets A/B: all T36 scripts green; SECURITY.md rules, PENTEST.md §9 rows.
- [x] **T36j – Deployment hardening from the pentest (Low/Info)** *(deps: T36g; lab part needs the owner's window)*
  - Findings PT-019, PT-020, PT-021, PT-022 – installer / database script / web.config; details in
    `.local/pentest/findings.md`. Server-wide Schannel settings stay untouched (shared lab server) – per-binding
    options + DEPLOYMENT.md guidance only.
  - Migration-safe re-apply of DB grants on existing installations; test that the app role is refused where intended.
  - Lab redeploy + retest; SECURITY.md rules, PENTEST.md §9 rows.
  - **Done 2026-12-07** (ADR-073): installer `-LegacyTls` (default Disable: `sslFlags` 65 + netsh `disablelegacytls`)
    and `-ExtendedProtection` (default Allow), choices kept in `appsettings.Server.json` → `Installer`; migration
    `AppRoleLogTablePrivileges` (+ `DatabasePrivilegeTests` with the real DB script); PT-022 accepted (IIS
    `customHeaders` duplicate the app's headers – lab test). "Kerberos only" dropped: `Negotiate:Kerberos` still
    accepted NTLM in the lab → server policy, documented. Lab runs 1.2.1-t36j; nmap grade A, grants verified.
  - Follow-up: Windows `curl.exe --negotiate` gets 401 under Extended Protection – lab check scripts use PowerShell
    `Invoke-WebRequest -Credential` (or Edge) from now on.

- [x] **T37 – Changelog in the app** *(deps: T35e; owner request 2026-12-07, ADR-072)*
  - `CHANGELOG.md` in the repo root, Keep a Changelog 1.1.0 + SemVer, written for users and admins (no internal
    refactorings; Security entries without vulnerability details). Backfill 1.0.0–1.2.0 + `[Unreleased]`.
  - Embedded in the web assembly at build time → the page shows exactly what the running build contains. Stable
    releases hide `[Unreleased]`; dev and pre-release builds show it.
  - Footer version (signed-in users) links to `/Changelog`, open to every signed-in user. Own small parser, Razor
    rendering, no raw HTML.
  - Release workflow: a stable tag needs a dated `## [X.Y.Z] - YYYY-MM-DD` section and an empty `[Unreleased]`; the
    section becomes the GitHub release notes.
  - CLAUDE.md Definition of Done: user-visible change → line under `[Unreleased]` in the same commit.
  - **Done 2026-12-07** (ADR-072): `CHANGELOG.md` (1.0.0–1.2.0 backfilled + `[Unreleased]` for T36h/T36i/T37),
    `Application/Common/Changelog` (parser + `ForBuild`), `/Changelog` page, footer link, `deploy/Get-ReleaseNotes.ps1`
    in `release.yml` (`--notes-file` instead of `--generate-notes`), CLAUDE.md DoD step 5. Tests: 22 unit (incl. the
    repository file), 6 integration (allowed/anonymous refused/footer link), 10 Pester.
  - Follow-up: the first real release (1.2.1/1.3.0) is the first run of the changelog check in GitHub Actions – move
    `[Unreleased]` to the dated section before tagging.

- [x] **T38 – Remember the picked day on "Book a desk" and "Occupancy"** *(deps: T17p; owner request 2026-12-07,
  tester feedback, ADR-074)*
  - The day (and slot) picked on the booking page was lost when visiting another page; it is now remembered until the
    end of that site-local day and shared with the occupancy page. Owner: remember the slot too; no user setting for now
    (backlog item); share with occupancy.
  - **Done 2026-12-07** (ADR-074): `Ui/RememberedDay` (cookie `ob.lastDay`, server-side "picked today" check),
    `BookingDisplay.RelativeDay` chip on both pages, `PageClient.GetPageWithCookieAsync`. Tests: `RememberedDayTests`,
    `BookingPageTests` (remembered, replaced, stale, past/beyond range, query wins), `OccupancyPageTests` (shared both
    ways).

## Later – only when the product owner confirms

- [ ] **T50 – End the external PoC test: tear down demo login and tunnel** *(deps: T17c; **ask the product owner
  first** – do not start until they confirm the external test is over)*
  - Lab: `Set-DemoLogin.ps1 -Disable` (`DemoLogin:Enabled=false`), `DemoTunnel.ps1 -Action Uninstall` (scheduled task,
    demo IIS site + app pool + its folder permissions, firewall rule group, tunnel folder), remove the demo accounts from `appsettings.DemoLogin.json`.
  - App: deactivate the demo users; remove site access grants given to them.
  - Keep the code (archived, off by default, ADR-023/044); update `.local/LAB.md` + `.local/SESSION.md`; mark done
    with the archive date.

## Backlog (future – not scheduled)

- Filter desks by equipment tag on the booking page (tags themselves: T17f).
- Pluggable authentication (owner 2026-12-06, low priority): document the identity contract the app needs (unique
  id, user name, display name, groups → Global Admin / site access, `users.external_id`), isolate the Windows-specific
  parts behind a setting (e.g. `Authentication:Mode = Windows | External`) and add tests with a non-Windows identity,
  so a self-hoster can plug in ASP.NET Core's OpenID Connect (Entra ID, Keycloak, …) with a small change. We do NOT
  build OIDC or local accounts ourselves; no custom login API, no plugin DLL loading, no trusted identity headers.
- Web farm (several IIS servers): shared Data Protection key store (file share + certificate or DB), one server for
  background e-mail (ADR-059).
- REST API `/api/v1` (read endpoints + booking) with API docs.
- Outbox dispatcher → Microsoft Graph (Outlook calendar events), Teams notifications.
- QR-code check-in + auto-release of no-shows.
- Meeting room booking (ResourceType = MeetingRoom, capacity).
- **Investigate:** show availability of the domain's conference rooms (Exchange room mailboxes). AD/LDAP only lists
  rooms + capacity (`msExchRecipientDisplayType` = 7, `msExchResourceCapacity`); free/busy must come from Exchange –
  Microsoft Graph `getSchedule` + `/places/microsoft.graph.room` (Exchange Online; app registration + certificate,
  `Calendars.ReadBasic`, scoped to room mailboxes via an application access policy) or EWS `GetUserAvailability`
  (on-prem; EWS in Exchange Online is being retired from Oct 2026). Sketch: `IRoomAvailabilityProvider` in Application,
  adapter in Infrastructure, read-only free/busy (no subjects/attendees), short cache. Open questions for the owner:
  Exchange Online / on-prem / hybrid? rooms exist as room mailboxes? view only or also book? link rooms to
  sites/buildings/floor plans?
- `reporting` schema views + read-only role for Power BI.
- Localization (UI language per user) – open item (owner 2026-12-07). The changelog stays English; a translation may
  add `CHANGELOG.<culture>.md`, maintained by its translators, and the app falls back to the English file when there is
  none for the user's language (ADR-072).
- **Consider (owner 2026-12-07):** a profile setting "Start on today / Remember the last picked day" for the booking
  and occupancy pages (T38 remembers the day for everyone, ADR-074 §6) – only if users ask for it.
- Favourite desks / recurring bookings (booking for a colleague/guest: T17m).
- SQL Server Standard provider (ADR-019): `Persistence/SqlServer/` mapping (PascalCase or snake_case – decide),
  `rowversion`, `OfficeBooking.Migrations.SqlServer`, overlap guard via `sp_getapplock` + re-check, log writer,
  Testcontainers lane (SQL Server Developer), lab/test-env verification incl. integrated security. Est. 2–4 days.
