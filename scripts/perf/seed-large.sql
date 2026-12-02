-- Large fictional data set for the scale & performance check (T25, docs/PERFORMANCE.md).
-- Run by scripts/perf-db.ps1 against a SEPARATE, freshly migrated database - never the dev or a production database.
--
--   5 sites x 2 buildings x 4 floors x 5 areas x 10 desks = 2,000 desks
--   5,000 users DOMAIN\perf.user0001..5000 (home site round robin) + role users DOMAIN\perf.*
--   ~1 year of bookings back + 4 weeks ahead on weekdays (about 60 % of the desks per day, 10 % half days,
--   5 % cancelled, 1 % guests), one "Created" audit row per booking, 1,000,000 system log rows over 90 days.
--
-- Everything is fictional. SIDs share the fake directory prefix; the generated users match
-- Directory:FakeGeneratedUsers (FakeDirectoryAccounts.Generated) so AD group lookups resolve to them.
-- Deterministic apart from "today": setseed() + generate_series. Takes 1-3 minutes.

\set ON_ERROR_STOP on
\timing on

BEGIN;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM sites WHERE code LIKE 'PERF%') THEN
        RAISE EXCEPTION 'Perf data already present - recreate the database (scripts/perf-db.ps1 reset)';
    END IF;
END $$;

SELECT setseed(0.25);

-- Global default policy (normally created by ReferenceDataJob): 30 days ahead, full + half day, no weekends.
INSERT INTO booking_policies (id, site_id, allowed_modes, workday_start, workday_end, half_day_split, max_days_ahead,
                              max_active_bookings_per_user, allow_weekends, check_in_required, created_at, created_by)
VALUES (gen_random_uuid(), NULL, 3, '08:00', '17:00', '12:00', 30, 10, false, false, now(), 'system')
ON CONFLICT DO NOTHING;

-- ---------------------------------------------------------------- locations
CREATE TEMP TABLE perf_sites (n int PRIMARY KEY, id uuid NOT NULL, code text NOT NULL, tz text NOT NULL) ON COMMIT DROP;
INSERT INTO perf_sites
SELECT n, gen_random_uuid(), 'PERF' || n,
       (ARRAY['Europe/Stockholm', 'Europe/Stockholm', 'Europe/London', 'America/New_York', 'Asia/Tokyo'])[n]
FROM generate_series(1, 5) n;

INSERT INTO sites (id, name, code, time_zone_id, created_at, created_by, is_active, show_booked_by, show_desk_labels_on_plan, plan_desk_fill)
SELECT id, 'Perf Site ' || n, code, tz, now(), 'system', true, n <> 2, false, 'Translucent' FROM perf_sites;

CREATE TEMP TABLE perf_buildings ON COMMIT DROP AS
SELECT s.n AS site_n, b AS building_n, gen_random_uuid() AS id, s.id AS site_id
FROM perf_sites s, generate_series(1, 2) b;
INSERT INTO buildings (id, site_id, name, sort_order, created_at, created_by, is_active)
SELECT id, site_id, 'Building ' || building_n, building_n, now(), 'system', true FROM perf_buildings;

CREATE TEMP TABLE perf_floors ON COMMIT DROP AS
SELECT b.site_n, b.building_n, f AS floor_n, gen_random_uuid() AS id, b.id AS building_id
FROM perf_buildings b, generate_series(1, 4) f;
INSERT INTO floors (id, building_id, name, sort_order, created_at, created_by, is_active)
SELECT id, building_id, 'Floor ' || floor_n, floor_n, now(), 'system', true FROM perf_floors;

CREATE TEMP TABLE perf_areas ON COMMIT DROP AS
SELECT f.site_n, f.building_n, f.floor_n, a AS area_n, gen_random_uuid() AS id, f.id AS floor_id
FROM perf_floors f, generate_series(1, 5) a;
INSERT INTO areas (id, floor_id, name, sort_order, created_at, created_by, is_active)
SELECT id, floor_id, 'Area ' || chr(64 + area_n), area_n, now(), 'system', true FROM perf_areas;

-- desk_no = 1..400 per site (used to pair desks with users per day)
CREATE TEMP TABLE perf_desks ON COMMIT DROP AS
SELECT a.site_n, s.id AS site_id, s.tz, gen_random_uuid() AS id, a.id AS area_id,
       format('B%s-F%s-%s%s', a.building_n, a.floor_n, chr(64 + a.area_n), lpad(d::text, 2, '0')) AS code,
       row_number() OVER (PARTITION BY a.site_n ORDER BY a.building_n, a.floor_n, a.area_n, d) AS desk_no
FROM perf_areas a JOIN perf_sites s ON s.n = a.site_n, generate_series(1, 10) d;
INSERT INTO desks (id, site_id, area_id, code, resource_type, capacity, is_bookable, created_at, created_by, is_active)
SELECT id, site_id, area_id, code, 'Desk', 1, true, now(), 'system', true FROM perf_desks;
CREATE INDEX ON perf_desks (site_n, desk_no);

-- ---------------------------------------------------------------- users
-- SIDs: S-1-5-21-1000000000-2000000000-3000000000-<200000 + i> (generated users), <199xxx> (role users).
CREATE TEMP TABLE perf_users ON COMMIT DROP AS
SELECT i, gen_random_uuid() AS id, ((i - 1) % 5) + 1 AS site_n,
       'S-1-5-21-1000000000-2000000000-3000000000-' || (200000 + i) AS sid,
       'perf.user' || lpad(i::text, 4, '0') AS name,
       'Perf User ' || lpad(i::text, 4, '0') AS display_name
FROM generate_series(1, 5000) i;
CREATE INDEX ON perf_users (site_n, i);

INSERT INTO users (id, object_sid, domain_username, normalized_domain_username, display_name, email, ad_office, home_site_id,
                   last_seen_at, directory_synced_at, created_at, created_by, is_active)
SELECT u.id, u.sid, 'DOMAIN\' || u.name, upper('DOMAIN\' || u.name), u.display_name, u.name || '@company.example',
       'Perf Site ' || u.site_n, s.id, now(), now(), now() - interval '400 days', 'system', true
FROM perf_users u JOIN perf_sites s ON s.n = u.site_n;

CREATE TEMP TABLE perf_role_users ON COMMIT DROP AS
SELECT r.name, r.role, r.site_n, gen_random_uuid() AS id,
       'S-1-5-21-1000000000-2000000000-3000000000-' || (199000 + r.k) AS sid
FROM (VALUES
    (1,  'perf.globaladmin',       'GlobalAdmin', NULL::int),
    (11, 'perf.siteadmin.p1',      'SiteAdmin',   1),
    (12, 'perf.sitemanager.p1',    'SiteManager', 1),
    (13, 'perf.poweruser.p1',      'PowerUser',   1),
    (14, 'perf.groupmanager.p1',   NULL,          1),  -- owns the big team on PERF1 (AD group Domain Users)
    (15, 'perf.groupmanager2.p1',  NULL,          1)   -- owns a 30-member team on PERF1
) AS r(k, name, role, site_n);

INSERT INTO users (id, object_sid, domain_username, normalized_domain_username, display_name, email, home_site_id,
                   last_seen_at, directory_synced_at, created_at, created_by, is_active)
SELECT r.id, r.sid, 'DOMAIN\' || r.name, upper('DOMAIN\' || r.name), initcap(replace(r.name, '.', ' ')),
       r.name || '@company.example', (SELECT id FROM perf_sites WHERE n = 1), now(), now(), now(), 'system', true
FROM perf_role_users r;

INSERT INTO user_role_assignments (id, user_id, role, site_id, created_at, created_by)
SELECT gen_random_uuid(), r.id, r.role, s.id, now(), 'system'
FROM perf_role_users r LEFT JOIN perf_sites s ON s.n = r.site_n
WHERE r.role IS NOT NULL;

-- 100 deactivated users (left the company) with history.
UPDATE users SET is_active = false, deactivated_at = now() - interval '30 days'
WHERE id IN (SELECT id FROM perf_users WHERE i % 50 = 0);

-- ---------------------------------------------------------------- access, teams
-- PERF1 is open to "Domain Users" (every account - the large-group case), the others to their own staff group.
INSERT INTO site_access_grants (id, site_id, group_name, normalized_group_name, created_at, created_by)
SELECT gen_random_uuid(), s.id, g.name, upper(g.name), now(), 'system'
FROM perf_sites s, LATERAL (SELECT CASE WHEN s.n = 1 THEN 'Domain Users' ELSE 'OB-Perf-' || s.code || '-Staff' END AS name) g;

-- 20 teams per site, each with a Group Manager from the site's users and 20 direct members.
CREATE TEMP TABLE perf_teams ON COMMIT DROP AS
SELECT s.n AS site_n, s.id AS site_id, t AS team_n, gen_random_uuid() AS id,
       (SELECT id FROM perf_users WHERE site_n = s.n ORDER BY i OFFSET t - 1 LIMIT 1) AS manager_id
FROM perf_sites s, generate_series(1, 20) t;
INSERT INTO teams (id, site_id, manager_user_id, name, created_at, created_by)
SELECT id, site_id, manager_id, 'Team ' || team_n, now(), 'system' FROM perf_teams;

INSERT INTO team_members (id, team_id, site_id, user_id, created_at, created_by)
SELECT gen_random_uuid(), t.id, t.site_id, u.id, now(), 'system'
FROM perf_teams t
JOIN LATERAL (SELECT id FROM perf_users u WHERE u.site_n = t.site_n ORDER BY u.i OFFSET 20 + (t.team_n - 1) * 20 LIMIT 20) u ON true;

-- Big team on PERF1: AD group "Domain Users" (5,000+ members) + its own staff group.
WITH team AS (
    INSERT INTO teams (id, site_id, manager_user_id, name, created_at, created_by)
    SELECT gen_random_uuid(), s.id, r.id, 'Everyone', now(), 'system'
    FROM perf_sites s, perf_role_users r WHERE s.n = 1 AND r.name = 'perf.groupmanager.p1'
    RETURNING id, site_id)
INSERT INTO team_members (id, team_id, site_id, group_name, normalized_group_name, created_at, created_by)
SELECT gen_random_uuid(), team.id, team.site_id, g, upper(g), now(), 'system'
FROM team, unnest(ARRAY['Domain Users', 'OB-Perf-PERF1-Staff']) g;

WITH team AS (
    INSERT INTO teams (id, site_id, manager_user_id, name, created_at, created_by)
    SELECT gen_random_uuid(), s.id, r.id, 'Project X', now(), 'system'
    FROM perf_sites s, perf_role_users r WHERE s.n = 1 AND r.name = 'perf.groupmanager2.p1'
    RETURNING id, site_id)
INSERT INTO team_members (id, team_id, site_id, user_id, created_at, created_by)
SELECT gen_random_uuid(), team.id, team.site_id, u.id, now(), 'system'
FROM team, (SELECT id FROM perf_users WHERE site_n = 1 ORDER BY i DESC LIMIT 30) u;

-- ---------------------------------------------------------------- bookings
-- Per site and weekday the site's users are shuffled and paired with desk numbers; ~60 % of the pairs book.
-- A user books only on the home site, so the user overlap constraint holds. Day boundaries in the site's time zone.
CREATE TEMP TABLE perf_bookings ON COMMIT DROP AS
WITH days AS (
    SELECT s.n AS site_n, s.tz, d::date AS day
    FROM perf_sites s, generate_series(current_date - 365, current_date + 28, interval '1 day') d
    WHERE extract(isodow FROM d) < 6),
shuffled AS (
    SELECT d.site_n, d.tz, d.day, u.id AS user_id, u.name,
           row_number() OVER (PARTITION BY d.site_n, d.day ORDER BY random()) AS desk_no
    FROM days d JOIN perf_users u ON u.site_n = d.site_n
    WHERE u.i % 50 <> 0 OR d.day < current_date - 30)
SELECT gen_random_uuid() AS id, k.id AS desk_id, k.site_id, x.user_id, x.name, x.day, x.tz, random() AS r
FROM shuffled x JOIN perf_desks k ON k.site_n = x.site_n AND k.desk_no = x.desk_no
WHERE random() < 0.6;

INSERT INTO bookings (id, desk_id, user_id, start_utc, end_utc, status, cancelled_at, cancelled_by_user_id,
                      created_at, created_by, guest_name, guest_company)
SELECT b.id, b.desk_id, b.user_id,
       (b.day + time '08:00') AT TIME ZONE b.tz,
       (b.day + CASE WHEN b.r < 0.10 THEN time '12:00' ELSE time '17:00' END) AT TIME ZONE b.tz,
       CASE WHEN b.r >= 0.95 THEN 'Cancelled' ELSE 'Active' END,
       CASE WHEN b.r >= 0.95 THEN (b.day + time '07:00') AT TIME ZONE b.tz END,
       CASE WHEN b.r >= 0.95 THEN b.user_id END,
       ((b.day + time '09:00') AT TIME ZONE b.tz) - (interval '1 day' * (1 + floor(b.r * 100)::int % 14)),
       'DOMAIN\' || b.name,
       CASE WHEN b.r BETWEEN 0.50 AND 0.51 THEN 'Guest ' || substr(b.id::text, 1, 6) END,
       CASE WHEN b.r BETWEEN 0.50 AND 0.505 THEN 'Example Corp' END
FROM perf_bookings b;

-- One "Created" audit row per booking (as the interceptor writes), plus one per cancellation.
INSERT INTO audit_entries (timestamp, user_id, username, entity_type, entity_id, action, new_values, site_id, correlation_id)
SELECT bk.created_at, bk.user_id, bk.created_by, 'Booking', bk.id::text, 'Created',
       jsonb_build_object('DeskId', bk.desk_id, 'UserId', bk.user_id, 'StartUtc', bk.start_utc, 'EndUtc', bk.end_utc,
                          'Status', 'Active', 'CancelledAt', null, 'CheckedInAt', null),
       pb.site_id, 'perf-' || substr(bk.id::text, 1, 8)
FROM bookings bk JOIN perf_bookings pb ON pb.id = bk.id;

INSERT INTO audit_entries (timestamp, user_id, username, entity_type, entity_id, action, old_values, new_values, site_id, correlation_id)
SELECT bk.cancelled_at, bk.user_id, bk.created_by, 'Booking', bk.id::text, 'BookingCancelled',
       jsonb_build_object('Status', 'Active'), jsonb_build_object('Status', 'Cancelled', 'CancelledAt', bk.cancelled_at),
       pb.site_id, 'perf-c' || substr(bk.id::text, 1, 8)
FROM bookings bk JOIN perf_bookings pb ON pb.id = bk.id
WHERE bk.status = 'Cancelled';

-- ---------------------------------------------------------------- system logs
-- 1,000,000 rows over the default 90-day retention: mostly Information, 5 % Warning, 0.5 % Error.
INSERT INTO system_logs (timestamp, level, message, message_template, module, action, username, site_id, exception,
                         correlation_id, request_path, properties)
SELECT now() - (interval '90 days' * (g / 1000000.0)),
       CASE WHEN g % 200 = 0 THEN 'Error' WHEN g % 20 = 0 THEN 'Warning' ELSE 'Information' END,
       CASE WHEN g % 200 = 0 THEN 'Unhandled exception for request ' || g
            WHEN g % 20 = 0 THEN 'Booking rejected for user DOMAIN\perf.user' || lpad((g % 5000 + 1)::text, 4, '0') || ': desk already booked'
            ELSE 'Booking created for desk B1-F1-A' || lpad((g % 10 + 1)::text, 2, '0') || ' by DOMAIN\perf.user' || lpad((g % 5000 + 1)::text, 4, '0') END,
       CASE WHEN g % 200 = 0 THEN 'Unhandled exception for request {Id}'
            WHEN g % 20 = 0 THEN 'Booking rejected for user {Username}: {Reason}'
            ELSE 'Booking created for desk {DeskCode} by {Username}' END,
       'Bookings', CASE WHEN g % 20 = 0 THEN 'Reject' ELSE 'Create' END,
       'DOMAIN\perf.user' || lpad((g % 5000 + 1)::text, 4, '0'),
       (SELECT id FROM perf_sites WHERE n = g % 5 + 1),
       CASE WHEN g % 200 = 0 THEN 'System.InvalidOperationException: perf test' END,
       'perf-log-' || g, '/', '{}'::jsonb
FROM generate_series(1, 1000000) g;

COMMIT;

ANALYZE;

SELECT 'sites' AS what, count(*) FROM sites WHERE code LIKE 'PERF%'
UNION ALL SELECT 'desks', count(*) FROM desks
UNION ALL SELECT 'users', count(*) FROM users
UNION ALL SELECT 'bookings', count(*) FROM bookings
UNION ALL SELECT 'audit_entries', count(*) FROM audit_entries
UNION ALL SELECT 'system_logs', count(*) FROM system_logs;
