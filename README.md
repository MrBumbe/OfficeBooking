# OfficeBooking

**Desk booking for the hybrid office.** See who is in, pick a desk on the floor plan and book it in two clicks –
signed in with your normal Windows account, no extra password.

Built for companies with one or many offices, running on your own Windows Server with Active Directory.

![Booking a desk on the floor plan](docs/images/booking-floor-plan.png)

> **Status:** under active development. Core booking, administration and reporting are in place.

## Highlights

- **Book on the floor plan** – free, booked and your own desks at a glance. Full day, half day or a custom time.
- **Works on your phone** – the same pages, laid out for a small screen.
- **Book for others** – a colleague, or an external guest with name and company.
- **Find a colleague** – see where someone sits in the next two weeks.
- **Many sites, one app** – each office has its own buildings, floors, rules and time zone.
- **Public holidays** – built-in calendars for Sweden and Germany (per state), or import your own; booking a holiday asks first, and admins see bookings made before a day became a holiday.
- **Single sign-on** – Windows Authentication against Active Directory; roles from AD groups.
- **Insight for managers** – occupancy dashboard, team attendance and a monthly report as PDF/CSV or e-mail.
- **Your brand** – set your own app name and logo; used in the header, browser tab, reports and e-mails.
- **Built for IT** – audit trail, system log viewer, retention rules, a scripted IIS install and automatic nightly
  updates from GitHub Releases with backup and rollback – the installed version and update status are shown in the app,
  where a global admin can pause automatic updates. Click the version in the footer for the
  [changelog](CHANGELOG.md) of the installed release.

## A closer look

<table>
  <tr>
    <td width="66%"><img src="docs/images/booking-dialog.png" alt="Booking dialog"></td>
    <td width="34%"><img src="docs/images/booking-mobile.png" alt="Booking on a phone"></td>
  </tr>
  <tr>
    <td>Click a free desk, confirm – done. Book several days in one go from a calendar.</td>
    <td>Same flow on mobile.</td>
  </tr>
</table>

**My bookings** – upcoming and past bookings; reschedule or cancel several at once.

![My bookings](docs/images/my-bookings.png)

**Dashboard** – bookings and occupancy per day, busiest days, most used desks, per-site utilization.

![Admin dashboard](docs/images/admin-dashboard.png)

**Attendance** – booked days per person and team, with a quick view of who rarely comes in.

![Attendance statistics](docs/images/attendance.png)

**Floor plan editor** – upload a drawing, place desks as shapes, draw areas; snapping and alignment included.

![Floor plan editor](docs/images/floor-plan-editor.png)

## Roles

| Role | Can |
|------|-----|
| Employee | Book, reschedule and cancel own desks, find colleagues |
| Group Manager | Book for their team and guests, see the team's attendance |
| Power User | Book for anyone and for guests on a site, manage the site's bookings |
| Site Manager | As Power User, plus teams and attendance for the whole site |
| Site Admin | Everything on a site, incl. buildings, floors, desks, floor plans and booking rules |
| Global Admin | All sites, users and roles, system settings, logs and audit trail |

Access to each site can be limited to specific users or AD groups.

## Tech stack

ASP.NET Core (.NET 10) · Razor Pages · Bootstrap 5 · EF Core · PostgreSQL · IIS with Windows Authentication.
No external services or CDNs – everything runs inside your network.

## Get started

| I want to… | Read |
|------------|------|
| Decide whether to try it (short summary for approvers) | [docs/OVERVIEW.md](docs/OVERVIEW.md) |
| Run it locally and contribute | [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) |
| Install it on a server (IIS + AD) and keep it updated | [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) |
| Understand the design | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) · [docs/DECISIONS.md](docs/DECISIONS.md) |
| Review security | [docs/SECURITY.md](docs/SECURITY.md) |
| Look at the database | [docs/DATABASE.md](docs/DATABASE.md) |
| Run the tests | [docs/TESTING.md](docs/TESTING.md) |
| Check performance at scale | [docs/PERFORMANCE.md](docs/PERFORMANCE.md) |
| See what's planned | [TODO.md](TODO.md) · [docs/REQUIREMENTS.md](docs/REQUIREMENTS.md) |

Quick start for developers (Windows, .NET SDK 10, Docker Desktop):

```powershell
./scripts/dev-db.ps1 up                        # local PostgreSQL in Docker
dotnet run --project src/OfficeBooking.Web     # http://localhost:5094 – with fictional demo data
```

## About this project

Developed with AI assistance (Claude Code); the working agreement for those sessions is in [CLAUDE.md](CLAUDE.md).
All names, sites and accounts in the screenshots and docs are fictional.

## License

[MIT](LICENSE). Bundled front-end libraries keep their own licenses (see `src/OfficeBooking.Web/wwwroot/lib`).
