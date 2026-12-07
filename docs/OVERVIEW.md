# OfficeBooking – architecture summary for approvers

A short, non-technical-first overview for people deciding whether to run OfficeBooking in a real environment. Details
are linked at the end.

## What it is

A desk booking web app for offices with one or many sites. Employees open it in the browser, are signed in
automatically with their Windows account, and book a desk on a floor plan for a day, half a day or a custom time.
Managers see occupancy and attendance; administrators manage sites, floors, desks and booking rules.

## How it is built

```text
 Employee's browser ──HTTPS, Windows sign-in (Kerberos/NTLM)──▶  IIS on your Windows Server
                                                                  OfficeBooking (ASP.NET Core, .NET 10)
                                                                    │
                              Active Directory ◀── LDAP, read only ─┤
                              PostgreSQL       ◀── TLS, limited DB account ─┘
                              (optional) SMTP server, GitHub Releases for updates
```

- **One web application** on your own server – no cloud service, no external accounts, no data leaves the network
  (except the optional update download from GitHub and optional report e-mails through your own SMTP server).
- **Technology:** ASP.NET Core 10 (server-rendered pages), Entity Framework Core, PostgreSQL 15+, IIS with Windows
  authentication, Bootstrap 5. All front-end libraries are shipped with the app (no CDNs).
- **Layered design:** business rules are kept apart from web, database and Active Directory code, and automated
  architecture tests check that this stays so.
- **Configuration** lives in one settings file outside the app folder, readable only by the app and administrators.

## Data and privacy

| Data | Source | Kept |
|------|--------|------|
| User name, display name, e-mail, office, AD groups | Active Directory, at sign-in | Refreshed from AD; kept with the user's bookings |
| Bookings (who, desk, time) | Users | Kept as history; never deleted |
| Guest names (external visitors) | Managers | Anonymised after 90 days (configurable) |
| Audit trail (who changed what) | App | 730 days (configurable) |
| System logs | App | 90 days (configurable) |

- All data is stored in your PostgreSQL database; the database is the only place that holds data (back it up).
- Whether colleagues' names are visible on the floor plan is a per-site setting.
- Monthly reports that contain names are marked as personal data, and every view and download is logged.

## Security in short

- **Sign-in:** Windows authentication only; the app has no passwords of its own. Intended for the **internal network
  only** – remote users come in through your VPN, never through a direct internet exposure.
- **Roles:** User, Group Manager, Power User, Site Manager, Site Admin, Global Admin. Site roles apply to their own
  sites only, and every admin page is filtered to what the viewer may manage. Roles can come from AD groups.
- **Database:** the app's database account can only read and write data (no schema changes); it cannot alter audit or
  log entries. Double bookings are prevented by the database itself, not only by the app.
- **Web hardening:** strict Content Security Policy, HTTPS with old TLS versions turned off, anti-forgery protection on
  every form, friendly error pages without technical details.
- **Testing:** more than 1,400 automated tests (including allowed and forbidden tests for each role) run on every change.
  An internal penetration test (December 2026) found no critical or high issues; all findings that needed changes are
  fixed and retested. It was carried out as part of development, not by an independent third party.

## Operations

- **Install:** a PowerShell installer sets up the IIS site, app pool, folder permissions, settings and database
  schema. You can run it again for updates or setting changes.
- **Updates:** optional nightly automatic updates from GitHub releases with a SHA-256 checksum check, a database backup
  before each update, a health check and automatic rollback. A global admin can pause them in the app, and they can be
  turned off on the server.
- **Monitoring:** `/health` endpoint (app + database); a system log viewer and an audit trail viewer in the app.
- **Performance:** checked with 5 sites, 2,000 desks, 5,000 users and about 340,000 bookings. Typical pages answer
  well under a second for one user at a time. This was a baseline check, not a load test.

## What you need for a trial

- A domain-joined Windows Server 2019+ with IIS and the ASP.NET Core 10 Hosting Bundle, plus a TLS certificate and a
  DNS name.
- PostgreSQL 15+ (the database and its two accounts are created by a supplied script).
- An AD group for the Global Admins, and the site URL in the browsers' Local intranet zone (GPO) for silent sign-in.
- The step-by-step guide is [DEPLOYMENT.md](DEPLOYMENT.md).

## Current limits

- Under active development (version 1.2); features are added between releases ([changelog](../CHANGELOG.md)).
- One application server (no load-balanced web farm yet); PostgreSQL only.
- Windows / Active Directory sign-in only; English user interface only.
- No Outlook/Teams integration and no meeting rooms yet.

## Further reading

[DEPLOYMENT.md](DEPLOYMENT.md) (installation, updates, backup) · [SECURITY.md](SECURITY.md) ·
[PENTEST.md](PENTEST.md) (test scope and results) · [ARCHITECTURE.md](ARCHITECTURE.md) ·
[DATABASE.md](DATABASE.md) · [PERFORMANCE.md](PERFORMANCE.md) · [DECISIONS.md](DECISIONS.md)
