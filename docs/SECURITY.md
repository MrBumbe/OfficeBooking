# Security

> Living document. Every task that touches auth, input handling, data access, logging or deployment
> must re-check the relevant checklist items below. Penetration test plan and results: [PENTEST.md](PENTEST.md).

## 1. Threat model (summary)

| Asset | Threats | Mitigations |
|-------|---------|-------------|
| Booking data | Unauthorized changes, double booking via race conditions | AuthZ on every action, ownership checks, DB exclusion constraints |
| Admin functions | Privilege escalation (user → site admin → global admin), cross-site admin | Policies + resource-based site handler, `IAccessScope` filtering on all admin queries, tests per role |
| User directory data (names, email, office) | Data exposure | Show only what's needed; occupancy privacy setting; no PII in URLs |
| Logs & audit | Tampering, PII leakage, log injection | Append-only usage from app, admin-only viewing, structured logging (no string concat), retention |
| Database | SQL injection, over-privileged account | EF Core parameterization only, no raw SQL with interpolation of user input, DML-only app account |
| Server config | Secrets leakage | No secrets in repo, user-secrets/env vars, `.local/` git-ignored |

## 2. Authentication

- Integrated Windows Authentication only (IIS `windowsAuthentication=true`, `anonymousAuthentication=false`).
- **Deployment scope (ADR-069):** internal network only. A site with Windows authentication enabled is never
  reachable directly from the internet (port forward, reverse proxy, tunnel); anything external (the PoC demo
  tunnel) goes to a separate IIS site with anonymous authentication only. No home-grown login method – other
  identity providers only through the planned pluggable-authentication contract (backlog).
- Kestrel in development uses `Microsoft.AspNetCore.Authentication.Negotiate`. A malformed Negotiate token is a 400
  (Warning, no stack trace) and the connection is closed, so the broken handshake state cannot affect later requests
  on it (T36i, PT-016).
- A fallback authorization policy requires an authenticated **and provisioned, active** user on **every** endpoint
  (authenticated + `ob:user_id` claim). Anonymous: `/health`, static assets, the friendly `/Error` + `/status/{code}`
  pages and the dev-only `/Dev/Impersonate` (404 unless impersonation is enabled in Development/Testing).
- Deactivated users (`users.is_active = false`) are authenticated by Windows but get no user id claim → 403.
- **Dev impersonation** (ADR-012):
  - Registered only if `IHostEnvironment` is `Development` or `Testing` AND `DevImpersonation:Enabled=true`.
  - Application **fails to start** if `DevImpersonation:Enabled=true` in any other environment.
  - UI shows a red banner "Impersonation active" whenever it is in use.
  - Only users that already exist in the database can be impersonated; the impersonation cookie/header is ignored
    when the handler is not registered (tested for Production).
  - `Directory:Provider=Fake` (fictional accounts) is likewise refused outside Development/Testing.
  - Covered by integration tests: Production/Staging refuse to start with it enabled; Production ignores the header/cookie.

- **Temporary demo login** (PoC test only, ADR-023/ADR-044): off by default (`DemoLogin:Enabled`), only on configured
  demo host names, required end date (`ExpiresAt`), local accounts with PBKDF2 hashes in the ACL-protected
  `appsettings.DemoLogin.json` (never AD passwords, never in git), rate-limited + antiforgery-protected login POST,
  logged logins, amber banner. An unknown username costs as much as a real one (dummy hash with the highest iteration
  count of the configured accounts), so response times do not reveal which accounts exist (T36i, PT-014). Internal
  hosts keep Windows authentication only (`/templogin` = 404). The Cloudflare
  tunnel client is isolated (loopback-only binding, firewall blocks private networks, `LOCAL SERVICE`) – see
  `docs/DEMO-LOGIN.md`. Must never be enabled on the production intranet installation.
- **Demo tunnel site (ADR-069/070, T36h):** the tunnel reaches its own IIS site + app pool with **anonymous
  authentication only** and custom IIS error pages – never the Windows-authentication site (otherwise the server
  answers an NTLM handshake from the internet: domain/computer names, AD password checks). That process runs with
  `DemoLogin:DedicatedSite=true` (no Negotiate handler, other hosts 404, background jobs off). In every process with
  the demo login on, a Windows authentication header (`Negotiate`/`NTLM`/`Kerberos`) on a demo host is answered with a
  bare 400 before authentication runs (Kestrel defence in depth). `DemoTunnel.ps1` self-checks that no challenge is
  answered before it starts the tunnel.
- **IIS site hardening (T36j, ADR-073):** the installer turns on Extended Protection (`tokenChecking=Allow`) on the
  site's Windows authentication – a token relayed from another TLS connection is refused. NTLM stays possible (site
  providers `Negotiate,NTLM`; `Negotiate:Kerberos` does not stop it with kernel-mode authentication) – refusing it is a
  server policy for the server owner (DEPLOYMENT.md §11).

## 3. Authorization

- Roles: `User`, `PowerUser` and `SiteManager` (booking management of their sites only – no locations, policy, booking
  access or roles), `SiteAdmin` (scoped to site ids, incl. locations), `GlobalAdmin` (ADR-032, ADR-053). One role per
  user and site; when AD groups give several, the highest wins (Site Admin > Site Manager > Power User).
  **Group Manager** (T27) is a team ownership, not a site role: it combines with any role and gives booking management
  for the members of the user's teams on that site only (book for them and for guests, names, cancel/move, lists
  filtered to the team) – checked with `IAccessScope.CanManageBookingsOf(siteId, userId)` / `CanBookFor`, never by site
  alone. Teams are managed by Site Managers, Site Admins of the site and Global Admins (`CanManageTeams`, site read from
  the team in the DB); every team change invalidates the Group Manager's cached access.
  **Attendance per person** (T28) is shown only to Site Managers, Site Admins of the site and Global Admins
  (`CanSeeSiteAttendance`) and, for the members of their own teams, to Group Managers; never to Power Users. The team
  filter is checked against the teams the viewer may see (another manager's team → 403).
  **Monthly report** (T29, ADR-055) holds only the parts the viewer sees on the pages (overview: `CanManageBookings`;
  attendance: as above); a CSV for a missing part → 403; site read from the DB. **Power Users see no names in
  statistics** (no "most active users" on the dashboard or in the report) – names in statistics need
  `CanSeeSiteAttendance` on every covered site.
  Site Admins grant site roles on their own sites only; Global Admin, GUI Global Admin groups and user
  deactivation are Global Admin only; the last way to become Global Admin cannot be removed; nobody deactivates themselves.
- Check on the server for every handler (page model / API) – never rely on hidden UI elements.
- Ids from query/filter values are scoped like the data they filter: a name or other detail looked up by such an id is
  shown only if the viewer may see that person/entity there (e.g. the site bookings user filter names only people with
  bookings on the site, for Group Managers only team members – T36i, PT-007).
- Site-scoped admin operations: resolve the entity's `SiteId` from the database (not from the form)
  and authorize against it (prevents IDOR by tampering with ids).
- Users may cancel/modify **only their own** bookings; admins may act on bookings within their scope.
- **Site access for booking** (T17k, ADR-046): sites are closed by default; users see and book only sites granted to
  them (AD group or user grant, optionally with a last day) – enforced in the booking service and every booking query
  (site lists, floor availability, floor plans and images, occupancy), not just hidden in the UI. Unreachable floors
  answer like missing ones (no information leak). Cancelling one's own booking stays possible after losing access.
  Grants are managed by the site's Site Admins / Global Admins; a manager booking for someone else is not limited by
  that person's grants (the manager's own scope decides).
- Every role/permission rule has an automated test (allowed + forbidden case).
- Role claims use the app-specific type `ob:role` (never `ClaimTypes.Role`), so Windows group names cannot be mistaken
  for application roles; role and site claims are only trusted together with `ob:user_id` (provisioned, active user).
- `BootstrapGlobalAdmins` is a first-run aid: it stops working as soon as a Global Admin is assigned in the database, and
  every bootstrap grant is logged as a Warning. Remove the entries after the first assignment.

## 4. Input & output handling

- Antiforgery tokens on all POST forms (Razor Pages default – do not disable).
- Server-side validation for all input; client-side validation is a convenience only.
- Razor encoding by default; never use `Html.Raw` with user-controlled data.
- No raw SQL with string interpolation of user input; use `FromSql` with parameters if raw SQL is needed.
- Free-text log search is parameterized (LINQ `ToLower().Contains()`, no wildcards from user input); the System Logs
  portal shows Site Admins only entries of their own sites, global entries only to Global Admins (ADR-037). The audit viewer uses the same scope rule (ADR-039).
- **File uploads** (floor plans, ADR-038): size limit on the request and the file; the type is detected from the file
  header (PNG/JPEG/WebP only – never trust the browser's content type or extension; no SVG); stored in the database,
  never on disk under the web root; served with the detected type, `nosniff` and a sandboxing CSP. Floor plans are
  limited to 40 megapixels in total (every viewer's browser decodes the whole image – T36i, PT-013). An upload larger
  than the page's request limit gets a 413 "Upload too large" page; any other unreadable form a 400 (PT-012).
- **NUL characters** (`%00`) in the path or query string → 400 before any page runs (PostgreSQL text cannot hold NUL;
  T36i, PT-011). Forms with NUL fail to parse → 400.
- **CSV exports** (ADR-055): cells starting with `=`, `+`, `-`, `@`, tab or CR get a leading `'` (formula/CSV
  injection); values with `;`, quotes or line breaks are quoted. Downloads are POST forms with antiforgery tokens.

## 5. HTTP hardening (T22, ADR-057)

- HTTPS only + HSTS outside Development (365 days, no `includeSubDomains`).
- TLS: the installer's binding refuses TLS 1.0/1.1 ("Disable legacy TLS" per binding – on Windows Server 2022 only
  TLS 1.2 AEAD suites and TLS 1.3 remain); Schannel server-wide is left to the server owner (T36j, PT-019).
- Security headers on every response, error pages included (`SecurityHeaders.UseSecurityHeaders`):
  `Content-Security-Policy` (own origin only, **no `unsafe-inline`** for scripts or styles, `object-src 'none'`,
  `frame-ancestors 'none'`), `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`,
  `Referrer-Policy: strict-origin-when-cross-origin`, `Permissions-Policy`, `Cross-Origin-Opener-Policy` /
  `Cross-Origin-Resource-Policy: same-origin`. Endpoint-specific headers win (floor plan images: sandbox CSP).
- Views: no inline `<script>`, no `on*=` handlers, no `style` attributes – use script files and `data-ob-style`
  (applied by `site.js` via the CSSOM). Enforced by `SecurityHeadersTests.Views_ContainNoInlineScriptStyleOrEventHandlers`.
- Antiforgery and TempData cookies `Secure` (always outside Development), `HttpOnly`, `SameSite=Strict` (TempData:
  T36i, PT-001). A failed antiforgery check on a readable form shows "Page expired – reload" (400; tokens are bound to
  the user's claims, so a role change invalidates open forms – PT-009).
- Only `GET`, `HEAD` and `POST` are served; every other method → 405 with `Allow` before authentication (T36i, PT-004).
  `/health` answers `GET`/`HEAD` only (PT-003).
- `Cache-Control: no-store` on every response that does not set its own caching (pages with booking data must not stay
  in shared or back/forward caches); static assets, floor plan images and the logo keep their own headers (PT-023).
- The exact version is shown in the footer to signed-in users only – not on anonymous 401/404 pages (PT-006).
- If the friendly `/Error` page itself fails (it authenticates again – e.g. database down), a static 500 page with the
  correlation id, security headers and HSTS is sent instead of an empty response (`UseFallbackErrorPage`, PT-002).
- No `Server` / `X-Powered-By` headers: Kestrel `AddServerHeader=false`, IIS via the app's `web.config`.
- Security headers come from the app only – never also from IIS `customHeaders` (IIS would send them twice; two CSPs
  intersect). Errors IIS answers before the app (request filtering) are static pages without them – accepted (PT-022).
- All front-end libraries served locally (no CDN, no third-party scripts).

## 6. Secrets & configuration

- Server configuration grants Global Admin (`Authorization:*`, ADR-025): protect it with NTFS ACLs (administrators
  write, app pool identity read only); the config-sourced admin groups and bootstrap entries are logged at startup.

- **Never commit:** connection strings with passwords, AD service account credentials, real usernames,
  real e-mail addresses, server names, domain names, certificates.
- Dev: `dotnet user-secrets` (Web project) and `.local/dev.env` (Docker Compose).
- Prod: server settings file `config\appsettings.Server.json` outside the app folder (ADR-028), written by
  `deploy/Install-OfficeBooking.ps1`; ACL administrators/SYSTEM full, app pool identity read only. The migration (DDL)
  password is used once by the installer and never stored on the server. The app pool runs as
  ApplicationPoolIdentity or a gMSA (`-AppPoolIdentity`, T24); PostgreSQL is reached with a dedicated DML-only login
  (password in the ACL-protected settings file). Integrated auth to PostgreSQL (GSSAPI with the gMSA) is possible but
  not set up by the installer.
- How to protect and check the configuration and how to recover admin access: [DEPLOYMENT.md](DEPLOYMENT.md#8-protecting-the-configuration).
- Example/placeholder values only in committed files (`DOMAIN\jdoe`, `company.example`).
- The git-ignored `.local/` folder holds session notes and dev credentials needed between
  development sessions (see `.local/README.md`, which is itself not committed).

## 7. Logging & privacy

- Log usernames (needed for troubleshooting) but **not** e-mail addresses or other PII in messages.
- Never log secrets, connection strings, tokens or full request bodies.
- Exception details/stack traces are shown only in the admin System Logs portal, never to end users
  (users get a correlation id – on the `/Error` page or as `correlationId` in ProblemDetails; T08 tests assert that
  neither the message nor a stack trace reaches the response).
- Log files contain usernames: the log folder is readable by administrators only, writable by the app pool
  (set by `deploy/Install-OfficeBooking.ps1`, T08b).
- The database log sink uses `COPY ... FROM STDIN`, which needs only `INSERT` on `system_logs` (no extra privileges).
- Logs and audit have configurable retention (GDPR: storage limitation).
- Monthly reports (ADR-055) contain names and usernames by the owner's decision: marked "Contains personal data", every
  view of the report page and every CSV download is audited (who, site, month, format, number of people). The report
  e-mail (T30) carries only a link – no personal data is sent automatically.
- Log messages use structured templates (`{DeskCode}`) – prevents log injection via concatenation. Control
  characters in string property values (CR, LF, TAB, NUL, other C0/C1, U+2028/2029) are escaped (`\r`, `\n`,
  `\u0000`) by `ControlCharacterEscapingEnricher` before any sink, so client-supplied values cannot forge lines in the
  text log
  (T36i, PT-010).

## 8. Database

- App runtime account: DML only (SELECT/INSERT/UPDATE/DELETE) on app schema; no DDL.
- Migration account: DDL, used only by deployment.
- Both created by `deploy/New-OfficeBookingDatabase.sql` (T24): `PUBLIC` has no access to the database or the `public`
  schema; default privileges give the app role DML on every object the owner creates later; passwords are set with
  psql `\password` (encrypted on the client, never in the server log).
- Audit trail and database log are append-only for the app role: SELECT/INSERT/DELETE (retention) on `audit_entries`
  and `system_logs`, SELECT only on `__ef_migrations_history` (migration `AppRoleLogTablePrivileges`, T36j, PT-021).
  A migration that recreates one of these tables must run `AppRoleLogTablePrivileges.RevokeSql` again;
  `DatabasePrivilegeTests` checks the allowed and refused statements with the real deployment script.
- Reporting account (Power BI, future): SELECT on `reporting` views only.
- Optimistic concurrency (`xmin` row version) on bookings and admin-edited entities.

## 9. Dependencies

- Central package management; run `dotnet list package --vulnerable --include-transitive` in each
  task that changes packages and before releases.
- Keep vendored front-end libraries' versions documented in `wwwroot/lib/README.md`.
- Check the **licence** of new packages and upgrades (e.g. PDFsharp/MigraDoc became AGPL from 6.5 – dropped in ADR-055).
- **Release supply chain (ADR-064):** servers with automatic updates install whatever is released from this repository.
  Release only from `main` (the workflow refuses other tags), protect `main` and `v*` tags, maintainers use 2FA.
  Workflows: GitHub actions pinned to commit SHAs, least `permissions`, `persist-credentials: false`, untrusted values
  (tag names) passed through `env`, never `${{ }}` inside `run`. Packages carry a SHA256 file and a build provenance
  attestation. The scheduled updater task (SYSTEM) runs only the copy in `<InstallRoot>\updater` (administrators +
  SYSTEM only) and never installs a new major version or a pre-release unattended (T35c). The app only **reads** the
  updater's status file (`config\update-status.json`, written by the updater, read-only for the app pool; no secrets)
  and shows it to Global Admins – it has no way to start or configure an update (T35e).
- **Pausing updates from the app (T35f, ADR-065):** a Global Admin can only *pause* automatic installs (`app_settings`
  row, audited). The updater reads it with its own migration account; the app pool gets no write path to anything the
  SYSTEM task acts on, and the server's `AutomaticUpdates` policy stays the ceiling (an unreadable or unknown value =
  no install). A compromised app or admin account can therefore stop updates, never start one.

## 10. Security checklist per task (Definition of Done)

- [ ] New endpoints require authentication (fallback policy) and the right role/scope. A new anonymous endpoint or
  antiforgery exemption fails `EndpointInventoryTests` until it is added to its allowlist on purpose.
- [ ] Forbidden-path test exists for new admin/site-scoped functionality.
- [ ] No secrets or personal data added to tracked files (`git diff --cached` reviewed).
- [ ] User input validated server-side; no `Html.Raw` on user data; no interpolated raw SQL.
- [ ] No inline scripts/styles/event handlers in views (CSP, ADR-057); no new external origins.
- [ ] Details looked up by an id from the query/form (names, titles) are scoped like the data itself; a new endpoint
  uses GET/HEAD/POST only; a response with data that may be cached sets its own `Cache-Control` on purpose.
- [ ] Errors logged with context; users see friendly message + correlation id.
- [ ] Audited entities changed only via tracked EF changes (no `ExecuteUpdate/ExecuteDelete`).
