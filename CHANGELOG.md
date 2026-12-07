# Changelog

All notable changes for users and administrators of OfficeBooking. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). Dates are release dates.

## [Unreleased]

## [1.3.0] - 2026-12-07

### Added

- Changelog page: click the version in the footer to see what changed in each release.
- "Book a desk" and "Occupancy" remember the day you picked (and the booking slot) until the end of the day, also when
  you switch between the pages; a label such as "In 2 days" shows when the day is not today.

### Changed

- The version number is shown to signed-in users only.
- A form that was open for too long now says "Page expired – reload" instead of a general error, and an upload that is
  too large says so.
- Floor plan images may be at most 40 megapixels.

### Security

- Hardened request handling, caching rules and error pages after an internal penetration test.
- The optional external demo login runs on its own IIS site without Windows authentication.
- The installer hardens the site's HTTPS binding (old TLS versions refused) and Windows sign-in (Extended Protection);
  both can be relaxed with installer parameters.
- The application's database account can no longer change audit and log entries, only add them and delete them for
  retention.

## [1.2.0] - 2026-12-03

### Added

- Global admins can pause automatic updates in System settings; the server's own update setting can also turn them off
  completely.

### Fixed

- Updates finish faster: the app pool no longer waits for idle browser connections before it stops.

## [1.1.0] - 2026-12-03

### Added

- System settings shows the installed version, the last update result and whether a newer release is available.
- Bookings made before a day became a public holiday are flagged for admins, who can keep or cancel them.

## [1.0.0] - 2026-12-03

First release.

### Added

- Book desks on the floor plan or in a list: full day, half day or a custom time, several days at once from a calendar.
- My bookings: upcoming and past bookings; reschedule or cancel several at once.
- Book for a colleague or for an external guest; find where a colleague sits in the next two weeks.
- Several sites, each with its own buildings, floors, desks, booking rules and time zone; access per site for users or
  AD groups.
- Public holiday calendars for Sweden and Germany (per state) or imported ones; booking a holiday asks first.
- Roles: Employee, Group Manager, Power User, Site Manager, Site Admin and Global Admin, from AD groups and the app.
- Teams, attendance statistics, an occupancy dashboard and a monthly report as PDF/CSV, also by scheduled e-mail.
- Floor plan editor: upload a drawing, place desks as shapes, draw areas.
- Custom app name and logo.
- Audit trail, system log viewer and retention settings.
- Scripted IIS installation and automatic nightly updates from GitHub Releases with backup and rollback.
