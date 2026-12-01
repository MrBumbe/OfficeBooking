# Desk Booking System – Project Requirements

> Source of truth for the original product requirements. Personal example data from the
> original brief has been replaced with placeholders. Clarifications made after the brief
> are recorded in [DECISIONS.md](DECISIONS.md).

## Project goal

Create a professional, enterprise-ready desk booking web application for internal company use.
The application must support future expansion from a single site to multiple sites and potentially
thousands of users across different locations. The solution will be hosted on a Windows Server
environment and integrated with Active Directory.

## Core technology stack

| Layer    | Technology |
|----------|------------|
| Backend  | ASP.NET Core (.NET 8 or later), Entity Framework Core, PostgreSQL |
| Hosting  | IIS, Windows Authentication enabled, no custom login page |
| Frontend | Bootstrap 5, responsive, modern and clean UI, desktop-first but mobile-friendly |

## Authentication & user identification

- Integrated Windows Authentication; users identified automatically through Active Directory.
- No username/password form. *Exception (product owner 2026-11-25, ADR-023): a temporary, off-by-default demo login
  for the external PoC test through a Cloudflare tunnel – local demo accounts only, archived after the PoC
  (implemented in T17c, ADR-044).*
- Store and display: domain username, display name, email address (when available),
  site/location (if available from AD).

Example:

```text
DOMAIN\jdoe
Jane Doe
jane.doe@company.example
```

## Multi-site architecture

Designed for multiple sites from day one.

```text
Site
└─ Building
     └─ Floor
         └─ Area
             └─ Desk
```

Examples: `Site A / Main Office / Floor 2 / Engineering / Desk A12`,
`Site B / Building B / Floor 1 / Open Office / Desk B17`.

No values may be hardcoded – everything is configurable through administration pages.

## Desk booking features

Users must be able to: view available desks, book desks, cancel bookings, view their own bookings,
see desk occupancy by date.

Booking rules: prevent double bookings, prevent overlapping bookings, store booking history,
record creation/modification timestamps.

Booking for others (product owner 2026-12-01, ADR-048): Site Managers, Site Admins and Global Admins can book in a
colleague's name, and for external guests without a domain account (free-text name + company, an internal host) –
several guest desks at the same time are allowed.

Roles for booking organisers (product owner 2026-12-01, ADR-053), all per site and assigned by Site Admins/Global Admins:
- **Power User** – books for anyone and for guests on the site, always sees who booked, cancels/moves bookings, sees the
  site's overview statistics.
- **Group Manager** – responsible for a team on a site (single users and/or AD groups, assigned by Site Admins, Site
  Managers or Global Admins); same rights as a Power User but for the team only, plus guests; attendance statistics for
  the team. A user may be in several teams – shown clearly.
- **Site Manager** – Power User rights plus attendance statistics per person/team for the whole site and team
  management; no admin functions (locations, policy, settings, roles are Site Admin only).
- Monthly report per site and month as a printable page (print / save as PDF in the browser) and CSV, contents
  following the dashboard/attendance rights, Power Users without names (T29, ADR-055); an e-mail with a link to the
  report on the first open day of each month, opt-in per site by the user (T30, ADR-056).

## Administration features

Admins manage: sites, buildings, floors, areas, desks, users (if required), booking policies.

Admin dashboard displays: number of bookings, most used desks, most active users,
occupancy statistics, site utilization.

## Logging & error handling

- Built-in structured logging; avoid dependency on external logging platforms.
- Levels: Information, Warning, Error, Critical.
- Logged fields: timestamp, user, action, module, error details, stack trace.
- Storage: PostgreSQL; optional rolling text files; retention for configurable periods.

Example:

```text
2026-11-23 14:23 | DOMAIN\jdoe | Create Booking | Error | Desk already booked
```

### Error management portal ("System Logs", admin only)

Search logs; filter by user, date, severity, site; view exception details.
Goal: administrators should not need IIS log files for normal troubleshooting.

## Audit trail

Audit: desk created/modified/deleted, booking created/modified/cancelled.
Store: user, timestamp, old value, new value.

## Database requirements

PostgreSQL; supports thousands of users, multiple sites and future integrations; uses migrations;
proper relational design.

## Security requirements

Windows Authentication; role-based access control with roles **User**, **Site Admin**
(manages only own site(s)) and **Global Admin** (manages all sites).

## Future-proofing (prepare, do not implement initially)

Outlook/Exchange, Microsoft Graph API, Teams notifications, QR-code desk check-in,
meeting room booking, occupancy reporting, Power BI dashboards.

## Non-functional requirements

Clean architecture, SOLID, EF Core migrations, dependency injection, proper exception handling,
comprehensive logging, maintainable codebase, production-ready structure.

All code, comments, documentation and database schemas in **English**.
