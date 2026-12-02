# Scale & performance check (T25)

> Measured 2026-12-02 on the developer workstation (Windows 11, app in Release on Kestrel, PostgreSQL 17 in Docker,
> same machine). Numbers are server round trips for one user at a time – a baseline, not a load test. Re-run after
> larger changes to queries or pages. Decision record: ADR-060.

## 1. Data set

`scripts/perf-db.ps1 reset` creates a **separate** database `officebooking_perf` in the dev container, applies all
migrations and runs `scripts/perf/seed-large.sql` (fictional data only, about 1 minute):

| What | Amount |
|------|--------|
| Sites | 5 (`PERF1`–`PERF5`, four time zones; `PERF2` hides names) |
| Buildings / floors / areas / desks | 10 / 40 / 200 / **2,000** (400 per site) |
| Users | **5,000** `DOMAIN\perf.user0001…` (1,000 per home site, 100 deactivated) + role users `DOMAIN\perf.*` |
| Bookings | **~338,000**: one year back + 4 weeks ahead, weekdays, ~60 % of desks per day, 10 % half days, 5 % cancelled, 1 % guests |
| Teams | 100 teams of 20 + on `PERF1` team "Everyone" (AD group `Domain Users`, 5,000 people) and a 30-person team |
| Access | `PERF1` granted to `Domain Users` (every account – the large-group case), the others to `OB-Perf-PERFn-Staff` |
| `audit_entries` | ~355,000 (one `Created` per booking + cancellations) |
| `system_logs` | 1,000,000 over 90 days (the default log retention) |

The app runs against it with `./scripts/perf-db.ps1 env | Invoke-Expression` (connection string, no dev seed, fake
directory with `Directory:FakeGeneratedUsers = 5000` so the AD groups resolve to the generated accounts) and
`dotnet run -c Release --project src/OfficeBooking.Web`. `Directory:FakeGroupMemberLookupDelay` simulates a slow AD
group query. `scripts/perf/measure.ps1` times 34 pages (1 warm-up + n runs, median) as the matching perf users;
PostgreSQL logs statements over 100 ms of that database (`docker logs officebooking-dev-db`).

## 2. Results

Median of 5 runs after the T25 changes (simulated AD group lookup 1.5 s, group cache on). "Before" = first run before
the changes, without AD delay.

| Page | Before ms / KB | After ms / KB | Note |
|------|---------------:|--------------:|------|
| Book a desk (floor, today) | 19 / 68 | 19 / 68 | |
| Book a desk as Group Manager of 5,000 people | 25 / 68 | 25 / 68 | 5,000 `ob:team_member` claims per request – no measurable cost |
| Occupancy | 26 / 56 | 27 / 56 | |
| My bookings (upcoming / history / page 5) | 9–11 | 8 | |
| Find colleague | 12 | 10 | result cap 20 |
| Site bookings 7 days / 366 days / last page / text search | 38 / 64 / 100 / 109 | 38 / 61 / 102 / 105 | paged (25) |
| People of a site granted to `Domain Users` | 83 | **39** | without the cache and a 1.5 s AD lookup: **6.1 s** |
| Dashboard all sites 30 days | 81 | 49 | |
| Dashboard one site 366 days | 158 | 72 | |
| Dashboard **all sites 366 days** | 701 | **312** | slowest page; ~314,000 booking rows aggregated in memory |
| Attendance site month / 366 days | 175 / **8,164 KB** | 62 / **157 KB** | per-person table now paged (100) |
| Attendance site 366 days | 191 / **12,188 KB** | 94 / 249 KB | |
| Attendance as Group Manager (5,000 people) | 153 / 8,138 KB | 58 / 132 KB | without the cache: 3.1 s |
| Team page "Everyone" (5,000 people) | 101 / **3,176 KB** | 45 / 82 KB | people paged (100); without the cache: 9.1 s |
| Monthly report (printable) | 85 / 2,296 KB | 86 / 2,296 KB | intentionally unpaged (print) |
| Users list / search / last page | 6–13 | 6–12 | paged |
| Audit first page / page 1,000 / user filter | 16 / 62 / 82 | 14 / 61 / 76 | `COUNT(*)` ~50 ms |
| Logs first page / page 1,000 / text search / level Error | 20 / 59 / 195 / 8 | 18 / 57 / 193 / 7 | 1 M rows |

All pages stay under 0.35 s; regular users' pages under 30 ms.

## 3. Findings and changes

| Finding | Change |
|---------|--------|
| Attendance listed every person on every page view – a site granted to `Domain Users` with one team on that group produced 8–12 MB of HTML (twice: "few or no days" card + table). | Per-person table paged (100 per page, `p`), filter "only few or no days" (`low=true`), the card shows the 10 lowest and links to the filter. Totals and team figures still count everyone. |
| Team page listed all people a team resolves to (3 MB for `Domain Users`). | People paged (100 per page). |
| AD group members were looked up on every view of the people page, team pages, attendance and every Group Manager role resolution – one in-chain LDAP query per group and view, seconds for a large group (simulated 1.5 s: 3–9 s per page). | `CachingDirectoryService`: group members cached per server for `Directory:GroupMemberCacheDuration` (default 5 min, 0 = off); concurrent lookups of one group share a call; "unknown / unavailable" is not cached. |
| Dashboard over a year on all sites: the query itself is ~60 ms; the rest is reading ~314,000 rows and aggregating per site-local day. | No change (0.3 s for a rare report). Moving the aggregation to SQL would need provider-specific time-zone SQL (ADR-019); revisit if the data grows by an order of magnitude. |
| Logs text search and audit user filter are unindexed substring scans (~190 / 80 ms on 1 M / 355 k rows). | No change – the tables are retention-bounded (ADR-037/039). |
| Guest anonymisation query (T20): a sequential scan of `bookings`, 10 ms on 338 k rows. | No index (daily batch). |
| Booking overlap pre-check / exclusion constraints, my bookings, site bookings: served by `ix_bookings_desk_id_start_utc`, `ix_bookings_user_id_start_utc` and the GiST constraints. | No new indexes needed. |
| Group Manager of 5,000 people carries 5,000 `ob:team_member` claims (built per request from the cached access). | No change – no measurable difference (claims are not sent to the browser with Windows authentication). |

Seed artefacts that do not apply to production: bookings use random v4 UUIDs (the app uses v7) and the seeded log ids
run backwards in time, which makes the retention delete scan slower than in reality.

## 4. Not covered

- Concurrency / load (many users at once), IIS in-process hosting and real Active Directory latency – check in the lab.
- Data beyond one year (audit retention is 2 years: roughly double the audit rows).
