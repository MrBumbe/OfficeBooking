# Deployment (IIS)

How to install OfficeBooking on a Windows server with IIS, Windows authentication and PostgreSQL, how to update it,
how to protect its configuration and how to get admin access back. All names below are placeholders
(`booking.company.example`, `DOMAIN\jdoe`, `db01.company.example`) – use your own.

```
 Browser (domain user) ──HTTPS + Kerberos/NTLM──▶ IIS site "OfficeBooking" ──▶ app pool "OfficeBooking"
                                                  (Windows + anonymous auth)     in-process ASP.NET Core 10
                                                                                 │  identity: ApplicationPoolIdentity or gMSA
                       Active Directory ◀──LDAP (users, groups)─────────────────┤
                       PostgreSQL ◀──TLS, DML-only login──────────────────────────┘
```

Scripts (in `deploy/` and in the installation package):

| File | Run by / where | Does |
|------|----------------|------|
| `New-OfficeBookingDatabase.sql` | DBA, once, `psql` as superuser | Database, owner (migration) role, DML-only app role, privileges |
| `New-OfficeBookingPackage.ps1` | Release workflow / build machine (repository) | `OfficeBooking-X.Y.Z.zip` (GitHub Releases) or `artifacts/package.zip`: published app (publish profile `IIS`), migration bundle `efbundle.exe`, scripts |
| `Install-OfficeBooking.ps1` | IIS server, administrator, Windows PowerShell 5.1 | Install **and** update: certificate, folders, app pool, settings file, ACLs, files, migrations, site, health check |
| `Update-OfficeBooking.ps1` | IIS server, administrator, Windows PowerShell 5.1 | Updates from GitHub Releases: download + SHA256, database backup, installer, health check, automatic rollback ([§7](#7-updates)) |
| `appsettings.Email.example.json` | Optional | Template for the monthly report e-mail ([below](#12-monthly-report-e-mail-smtp)) |

The installer is idempotent – run it again for every update or setting change. Its full help:
`Get-Help .\Install-OfficeBooking.ps1 -Full`. Design decisions: ADR-014, ADR-025, ADR-028, ADR-059 in
[DECISIONS.md](DECISIONS.md).

## 1. Requirements

**IIS server**

- Windows Server 2019 or later, joined to the domain, reachable by users on the internal network only.
  **Supported deployment = internal network with Windows authentication (ADR-069).** Never make the site reachable
  directly from the internet – no port forward, reverse proxy or tunnel to an IIS site that has Windows
  authentication enabled. Remote users come in through your VPN / remote-access solution. The temporary external
  PoC test uses a separate anonymous-only site ([DEMO-LOGIN.md](DEMO-LOGIN.md)).
- IIS with Windows authentication and the PowerShell module `WebAdministration`:

  ```powershell
  Install-WindowsFeature Web-Server, Web-Windows-Auth, Web-Scripting-Tools, Web-Mgmt-Console
  ```

- **ASP.NET Core 10 Runtime – Windows Hosting Bundle** (from dotnet.microsoft.com), installed **after** IIS. If IIS
  was added later, run the bundle's installer again (Repair). Then `net stop was /y; net start w3svc`.
  The app is framework-dependent (win-x64), so security updates of the runtime come with Windows Update / the bundle.
- A TLS certificate for the host name (SAN must contain it), as PFX file or already in `LocalMachine\My`.
  The installer refuses a certificate that does not cover the host name.
- A DNS record `booking.company.example` → the IIS server.
- Outbound: TCP to PostgreSQL (5432), LDAP to the domain controllers, optionally SMTP; for the updater HTTPS to
  GitHub and the PostgreSQL client tools ([§7](#7-updates)).

**PostgreSQL**

- PostgreSQL 15 or later with the `btree_gist` extension available (part of the standard `contrib` package; it is a
  trusted extension, the database owner creates it in the first migration).
- TLS recommended: the installer's default is `-DatabaseSslMode VerifyFull`, which requires that the IIS server trusts
  the PostgreSQL server's certificate (its CA in `LocalMachine\Root`) and that the host name matches.

**Browsers** must send Windows credentials automatically: put `https://booking.company.example` in the **Local
intranet** zone (GPO "Site to Zone Assignment List"; Edge and Chrome follow it), otherwise users get a sign-in prompt.

## 2. Active Directory

1. **Global Admin group** – an AD group (for example `OB-GlobalAdmins`) whose members administer the whole application.
   The installer writes it into the server configuration (root of trust, ADR-025). More Global Admin groups, Site
   Admins and other roles are managed in the application afterwards.
2. **App pool identity** – choose one:

   | Identity | When | Kerberos SPN on | Installer |
   |----------|------|-----------------|-----------|
   | `ApplicationPoolIdentity` (default) | One server, nothing else needed | the server's computer account `DOMAIN\WEB01$` | (no parameter) |
   | **gMSA** (group Managed Service Account) | Company policy wants a named service account; several servers later | the gMSA `DOMAIN\svc-officebook$` | `-AppPoolIdentity 'DOMAIN\svc-officebook$'` |

   Either way the app reaches AD (user details, group membership) and PostgreSQL as that identity; reading users and
   groups needs no extra AD rights. A gMSA is created by a domain admin and installed on the server:

   ```powershell
   # Domain admin (once; KDS root key must exist in the domain):
   New-ADServiceAccount -Name svc-officebook -DNSHostName svc-officebook.company.example `
       -PrincipalsAllowedToRetrieveManagedPassword 'WEB01$'
   # On the IIS server (RSAT-AD-PowerShell):
   Install-ADServiceAccount svc-officebook
   Test-ADServiceAccount svc-officebook     # must return True
   ```

   With a gMSA the installer sets `useAppPoolCredentials=true` on Windows authentication, so Kerberos tickets for the
   SPN are decrypted with the gMSA's key.
3. **SPN** for Kerberos – on exactly **one** account (a duplicate SPN breaks Kerberos; NTLM still works as fallback):

   ```powershell
   setspn -S HTTP/booking.company.example DOMAIN\WEB01$            # ApplicationPoolIdentity
   setspn -S HTTP/booking.company.example DOMAIN\svc-officebook$   # or: gMSA
   ```

   Not needed when the host name is the server's own name (`HOST/` covers it).

## 3. Database

Run the script once as a PostgreSQL superuser (or a role with `CREATEROLE` and `CREATEDB`). It asks for both passwords
interactively (`\password` – encrypted on the client, never in the server log or a file):

```powershell
psql -h db01.company.example -U postgres -d postgres -f New-OfficeBookingDatabase.sql -v db=officebooking -v owner=officebooking -v app=officebooking_app
```

| Role | Used by | Rights |
|------|---------|--------|
| `officebooking` (owner) | The migration bundle, at deployment only. Its password is typed into the installer and never stored. | Owns the database and schema `public` (DDL). |
| `officebooking_app` | The running application (password in the server settings file) | `CONNECT`; `SELECT/INSERT/UPDATE/DELETE` on all tables, sequences, functions the owner creates (default privileges). No DDL. Audit trail and database log are append-only: `SELECT/INSERT/DELETE` (retention) on `audit_entries` and `system_logs`, only `SELECT` on `__ef_migrations_history` – a migration takes the rest back, also on existing installations (ADR-073). |

`PUBLIC` gets no access to the database or the schema. Then allow the IIS server in `pg_hba.conf` (both roles, TLS
only) and reload (`SELECT pg_reload_conf();`):

```
hostssl  officebooking  officebooking,officebooking_app  192.0.2.10/32  scram-sha-256
```

Backups: the database is the only state (bookings, settings, floor plan images, audit, logs). Use your normal
PostgreSQL backup (`pg_dump -Fc` daily plus before each update, or continuous archiving).

## 4. Get the installation package

**Download** `OfficeBooking-X.Y.Z.zip` from the repository's GitHub Releases (built and tested by the release workflow,
ADR-064) and check it against the `.sha256` file next to it:

```powershell
(Get-FileHash .\OfficeBooking-1.4.0.zip -Algorithm SHA256).Hash   # must equal the hash in OfficeBooking-1.4.0.zip.sha256
```

Optional, with the GitHub CLI: `gh attestation verify .\OfficeBooking-1.4.0.zip --repo <owner>/OfficeBooking` proves
that the zip was built by the repository's release workflow.

**Or build it** on a machine with the repository and the .NET 10 SDK:

```powershell
./deploy/New-OfficeBookingPackage.ps1 [-Version 1.4.0]   # -> artifacts/package.zip
```

It publishes with the profile `src/OfficeBooking.Web/Properties/PublishProfiles/IIS.pubxml` (Release, win-x64,
framework-dependent, in-process hosting), builds `migrations/efbundle.exe`, removes `appsettings.Development.json` and
writes `version.txt` (version, commit, build time – also into `app\`, so the installed version is known). The package
contains no settings or secrets.

## 5. Install

Copy `package.zip` to the server, then in an **elevated Windows PowerShell 5.1** (not PowerShell 7 – the IIS module):

```powershell
Unblock-File .\package.zip; Expand-Archive .\package.zip C:\OfficeBookingStage\2026-12-01
cd C:\OfficeBookingStage\2026-12-01
.\Install-OfficeBooking.ps1 -HostName booking.company.example -PfxPath C:\certs\booking.pfx `
    -DatabaseHost db01.company.example -AppDatabaseUser officebooking_app -MigrationDatabaseUser officebooking `
    -GlobalAdminGroups 'OB-GlobalAdmins'
    # optional: -AppPoolIdentity 'DOMAIN\svc-officebook$'  -BootstrapGlobalAdmins 'DOMAIN\jdoe'  -DirectoryDomain company.example
```

It asks for the PFX password and both database passwords, then:

| Step | Result |
|------|--------|
| Certificate | PFX imported into `LocalMachine\My` (or `-CertificateThumbprint`), SAN checked |
| Folders | `C:\inetpub\OfficeBooking\app` (binaries), `\config` (settings), `\data\logs` (log files) – `-InstallRoot` to change |
| App pool | `OfficeBooking`: No Managed Code, identity (above), user profile loaded, environment variable `OFFICEBOOKING_SETTINGS_FILE` |
| Settings | `config\appsettings.Server.json`: app connection string, `Authorization:GlobalAdminGroups` / `BootstrapGlobalAdmins`, `Directory:*`, log path. Values you do not give are kept from the existing file. |
| ACLs | See [§8](#8-protecting-the-configuration) |
| Files | App pool stopped, `app` mirrored from the package (`robocopy /MIR`) |
| Migrations | `efbundle.exe` with the owner role (skip with `-SkipMigrations`) |
| Site | `OfficeBooking`, `https` binding `booking.company.example:443` with SNI and its own certificate binding (other sites and IP bindings are never touched), Windows **and** anonymous authentication |
| Check | App pool + site started, `GET https://booking.company.example/health` must return 200 |

**Why anonymous authentication is on:** only `/health` and the static files of the error pages are anonymous; every
other request is challenged by the application's fallback policy, and IIS then negotiates Windows authentication
(Kerberos, or NTLM as fallback). The authentication sections are locked at server level, so the installer sets them
per site in `applicationHost.config` – not in the app's `web.config` (ADR-028).

**Hosting:** in-process in `w3wp.exe` (ASP.NET Core Module V2); `stdoutLogEnabled` stays off – the app writes its own
log files to `data\logs` and to the database.

**Next:** set up the updater ([§7](#7-updates)) – later versions are then installed with one command.

## 6. First run

1. **Reference data** is created automatically shortly after the first start: the **global default booking policy**
   with the built-in defaults (full and half day, 08:00–17:00, half-day split 12:00, book up to 14 days ahead, at most
   10 upcoming bookings per user). The log shows `Created the global default booking policy with the built-in
   defaults (first run)` (module `Database`, action `EnsureReferenceData`). If the database is not reachable yet, the
   app retries every minute and uses the same built-in defaults meanwhile. No other reference data is needed –
   system settings without a saved value use their defaults (ADR-051).
2. **Sign in as a Global Admin**: a member of the configured AD group opens `https://booking.company.example/`. The
   **Admin** menu appears. Group changes in AD take effect within 10 minutes (role cache) or after an app pool recycle.
   No AD group yet? Install with `-BootstrapGlobalAdmins 'DOMAIN\jdoe'` – that user is Global Admin only **as long as no
   user holds a Global Admin assignment in the database**; assign a permanent admin in **Admin → Users & roles**, then
   remove the bootstrap entry (`-BootstrapGlobalAdmins @()` when re-running the installer). A Warning is logged at every
   start while the entry exists.
3. **Set up the application** in this order:
   1. **Admin → Locations**: sites (time zone!), buildings, floors, areas, desks; floor plans.
   2. **Who may book** on each site (AD groups or users – **Admin → Site bookings**), **Site Admins** / Site Managers
      per site (**Admin → Users & roles**).
   3. **Booking policies**: review the global default; per-site overrides if needed.
   4. **System settings**: retention of logs, audit and guest data.
   5. Optional: monthly report e-mail ([below](#12-monthly-report-e-mail-smtp)).
4. **Check**: **Admin → System logs** has no Errors; the start-up entries of module `Security` list the configured Global Admin
   groups.

## 7. Updates

Updates come as releases of the repository (`OfficeBooking-X.Y.Z.zip`, [§4](#4-get-the-installation-package)) and are
installed by **`Update-OfficeBooking.ps1`** (in every package, ADR-064). It takes a database backup, installs, checks
the result and rolls back by itself if the new version does not come up. Set it up once, turn on the nightly scheduled
task, and minor and patch releases install themselves:

```powershell
.\Update-OfficeBooking.ps1 -Configure                                              # once, from the package
C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1 -RegisterSchedule        # nightly at 03:00
```

### Set up the updater (once)

Requirements on the IIS server:

- **PostgreSQL client tools** (`pg_dump`, `pg_restore`, `psql`) of the server's major version or newer – e.g. the
  "Command Line Tools" component of the PostgreSQL Windows installer (found under `C:\Program Files\PostgreSQL\<n>\bin`).
  The EDB "binaries" zip works too (copy `pgsql\bin` to `C:\Program Files\PostgreSQL\<n>\bin`), but it needs the
  Microsoft Visual C++ 2015–2022 x64 runtime – `pg_dump --version` exiting with `-1073741515` means it is missing.
- Outbound HTTPS to `api.github.com`, `github.com` and `objects.githubusercontent.com` (directly or through a proxy) –
  or copy packages by hand (`-PackagePath`, below).
- The migration (owner) account must own schema `public` (it does after `New-OfficeBookingDatabase.sql`).

From the unpacked package, in an elevated Windows PowerShell 5.1:

```powershell
.\Update-OfficeBooking.ps1 -Configure
    # optional: -MigrationDatabaseUser officebooking  -PgBinDirectory 'C:\Program Files\PostgreSQL\17\bin'
    #           -BackupDirectory D:\OfficeBookingBackups  -BackupRetention 5  -Proxy http://proxy.company.example:8080
    #           -AutomaticUpdates MinorAndPatch|PatchOnly|CheckOnly
```

It finds the site, host name and database in the existing installation, asks once for the **migration account's
password**, tests the connection, pg_dump's version and the schema owner, and stores everything in
`C:\inetpub\OfficeBooking\updater` – a folder that only administrators and SYSTEM can read (not the app pool):

| File | Content |
|------|---------|
| `updater.json` | Settings (no secrets). Run `-Configure` again with a parameter to change one. |
| `migration.secret` | The migration password, encrypted with DPAPI for this machine. Needed because updates run the migrations; change it with `-Configure -MigrationDatabasePassword (Read-Host -AsSecureString)`. |
| `Update-OfficeBooking.ps1` | The updater itself – run it from here; it replaces itself with each new version. |
| `backups\`, `logs\`, `packages\`, `state.json` | Database backups (newest 5 kept), one log per run, the installed and the previous package, the last result. |

**Status in the app (T35e).** After every run and every `-Configure`/`-RegisterSchedule`/`-UnregisterSchedule` the
updater also writes `C:\inetpub\OfficeBooking\config\update-status.json`: installed version, `AutomaticUpdates`
policy, schedule time, last result (with the log file path), the newest release seen on GitHub and a blocked release –
no secrets, no database settings. The config folder's ACL lets the app pool read it; only administrators and SYSTEM
write it. Global Admins see it under **Administration → System settings → Version and updates**, together with the
running version and a hint when a newer release exists or the scheduled task has not reported for two days. Another
location: `Updater:StatusFile` in the server settings. After updating from a version without T35e the status appears
after the updater's next run.

### Automatic updates

```powershell
C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1 -RegisterSchedule -At 03:00 -AutomaticUpdates MinorAndPatch
C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1 -UnregisterSchedule      # back to manual updates
```

`-RegisterSchedule` creates the scheduled task **`\OfficeBooking\Updater (OfficeBooking)`** (the IIS site name in
brackets): daily at the given server time (default `03:00`; run it again to change time or policy), as **SYSTEM**,
running `updater\Update-OfficeBooking.ps1 -Unattended`. A run that was missed (server off) is not caught up during the
day. Pick a time when nobody books – the site is down for a few minutes when an update is installed.

An unattended run never asks and installs only what `AutomaticUpdates` allows:

| `AutomaticUpdates` | Installed automatically |
|--------------------|-------------------------|
| `MinorAndPatch` (default) | 1.4.0 → 1.4.1 and 1.4.0 → 1.5.0 |
| `PatchOnly` | 1.4.0 → 1.4.1 only |
| `CheckOnly` | nothing – only reports a new version (event 1004) |
| `Off` | nothing – the scheduled run does not even check (event 1005); the status file still says `Off` |

Never installed unattended, whatever the policy – run the updater by hand for these:

- a new **major** version (2.0.0) – it may need manual steps; read its release notes first;
- pre-releases (`-rc.N`);
- the first update of an installation from before versioned packages (installed version unknown);
- a release whose update **failed and was rolled back** – so a broken release does not take the site down every night.
  A newer release is tried again; a successful update (by hand or automatic) lifts the block. After a **failed
  rollback** (exit code 2) nothing is installed automatically until the installation is repaired and an update succeeds.

**Pausing from the app (T35f, ADR-065).** `AutomaticUpdates` is the server's **ceiling**. A Global Admin can
additionally **pause** automatic updates on *System settings → Version and updates* (stored in `app_settings`,
key `Updates:AutomaticInstalls`, audited). Before an unattended install the updater reads that switch from the database
with the migration account; when it is paused the release is skipped (event 1004, "paused by a Global Admin") – the
nightly check still runs. The switch can never allow more than the server: with `CheckOnly`, `Off` or no scheduled task
the app's "Allow" button is disabled ("Turned off on the server"). If the switch cannot be read (database down), nothing
is installed and the run fails before any change (event 2003). Turning automatic updates **off on the server**:
`-RegisterSchedule -AutomaticUpdates Off` (or `CheckOnly`), or `-UnregisterSchedule`.

Each skipped update writes event **1004** (Warning) with the reason. `-Status` shows the policy, the task's next and
last run and any block. Try the task once right away: `Start-ScheduledTask -TaskPath '\OfficeBooking\' -TaskName
'Updater (OfficeBooking)'`, then `-Status`. Monitoring: alert on events 1004, 2001–2003 of source
`OfficeBooking Updater` (or a non-zero last task result). The proxy, if any, is used with the computer account's
credentials (SYSTEM).

### Update by hand

```powershell
C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1 -CheckOnly   # installed vs. newest version
C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1              # update (asks first; -Yes does not)
C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1 -Status      # installed version, last result, backups
```

Without internet: copy `OfficeBooking-X.Y.Z.zip` **and** its `.sha256` to the server and run
`...\Update-OfficeBooking.ps1 -PackagePath D:\OfficeBooking-X.Y.Z.zip`. A specific release: `-Version X.Y.Z`.

A run:

1. Finds the newest release (not drafts or pre-releases); nothing to do when it is not newer than the installed version
   (`app\version.txt`). Downgrades are refused. A new **major** version gets a warning – read its release notes.
2. Downloads the zip, checks its SHA256, unpacks it.
3. Pre-flight (nothing has changed yet): database reachable with the migration account, pg_dump new enough, free disk
   space for the backup.
4. Stops the app pool, takes a `pg_dump` backup (custom format; the app is stopped, so it is consistent) and copies the
   current `app` folder.
5. Runs the **new** package's `Install-OfficeBooking.ps1` with the stored settings (files, migrations, start,
   `/health`). Certificate, app pool identity (gMSA), log path, admin groups and the app's connection string are kept.
6. **On failure it rolls back by itself:** if the migration history changed, the database is restored from the backup
   (schema `public` dropped and recreated and the backup restored in **one** transaction), the previous `app` folder is
   copied back and started, and `/health` is checked again.

The site is down from step 4 to the end of step 5 – usually a few minutes (backup + migrations). Stopping the app pool
takes seconds: IIS would keep the worker process until the pool's `shutdownTimeLimit` (90 s) while any client holds an
idle keep-alive connection, so once the ASP.NET Core Module reports the app's shutdown (event 1033) the updater and the
installer end the lingering `w3wp.exe` of this pool (T35g, ADR-066). Every run writes
`updater\logs\update-<time>.log` and entries in the Windows **Application** event log, source `OfficeBooking Updater`:

| Event ID | Level | Meaning |
|----------|-------|---------|
| 1000 / 1001 | Information | Update started / finished |
| 1003 | Information | A newer version is available (`-CheckOnly`) |
| 1004 | Warning | A newer version is available but was not installed unattended (reason in the message) |
| 1005 | Information | Scheduled run with `AutomaticUpdates = Off` – nothing checked |
| 1010 / 1011 / 1012 | Information | Updater configured / scheduled task registered / removed |
| 2001 | Error | Update failed and was rolled back – the previous version runs |
| 2002 | Error | Update failed **and** the rollback failed – manual action (below) |
| 2003 | Error | Update failed before anything was changed |

Exit codes: `0` done / nothing to do, `1` failed (unchanged or rolled back), `2` rollback failed.

**Manual rollback** (exit code 2, or a release that starts but misbehaves): stop the app pool; restore the backup the
log names (`updater\backups\officebooking-<old version>-<time>.dump`) as the migration account, in one transaction
(`-1`):

```powershell
$bin = 'C:\Program Files\PostgreSQL\17\bin'
& "$bin\pg_restore.exe" -f restore.sql <backup.dump>
"DROP SCHEMA public CASCADE; CREATE SCHEMA public; COMMENT ON SCHEMA public IS 'standard public schema';" | Set-Content reset.sql
& "$bin\psql.exe" -h db01.company.example -U officebooking -d officebooking -1 -v ON_ERROR_STOP=1 -f reset.sql -f restore.sql
```

then run `Install-OfficeBooking.ps1 -SkipMigrations` from the previous package (`updater\packages\<old version>`), or
copy `updater\previous-app` back to `app` and start the app pool.

### Without the updater

1. Back up the database (`pg_dump -Fc -f officebooking-before-<version>.dump …`).
2. Copy and unzip the new package into a new staging folder on the server.
3. Run the installer again with the database host and the migration user (it asks only for the migration password;
   certificate, app pool identity, log path, the app connection string and admin settings are kept unless you give
   new values):

   ```powershell
   .\Install-OfficeBooking.ps1 -HostName booking.company.example -DatabaseHost db01.company.example -MigrationDatabaseUser officebooking
   ```

4. Check `/health`, sign in, look at **Admin → System logs**.

**Rollback:** migrations are not reversed automatically. Restore the database dump taken in step 1 and run the
installer from the previous package with `-SkipMigrations`.

### Changing a setting

Admin groups, database password, log path, gMSA: run the installer with only the changed parameter (plus `-HostName`,
and `-SkipMigrations` if you do not want to migrate). `-AppPoolIdentity ApplicationPoolIdentity` switches from a gMSA
back to the built-in identity. A renewed certificate: `-CertificateThumbprint <new>` (or `-PfxPath`) once; later runs
keep the bound certificate. Rotating the app's database password: `ALTER ROLE officebooking_app PASSWORD …` (or
`\password`) on the database, then re-run the installer with `-DatabaseHost` and `-AppDatabaseUser` – it asks for the
new password. Rotating the **migration** password: also `-Configure -MigrationDatabasePassword …` for the updater.

## 8. Protecting the configuration

`config\appsettings.Server.json` decides who is Global Admin and holds the app's database password, so only
administrators may change it (ADR-025). The installer removes inherited permissions and sets:

| Path | Administrators, SYSTEM | App pool identity | Everyone else |
|------|------------------------|-------------------|---------------|
| `C:\inetpub\OfficeBooking` | Full control | Read (this folder only) | none |
| `…\app` | Full control | Read & execute | none |
| `…\config`, `appsettings.Server.json`, `appsettings.Email.json` | Full control | **Read** | none |
| `…\data` | Full control | Read (this folder only) | none |
| `…\data\logs` | Full control | Modify | none (log files contain user names) |

Check after changes and from time to time:

```powershell
icacls C:\inetpub\OfficeBooking\config\appsettings.Server.json
icacls C:\inetpub\OfficeBooking\config
```

Expected: `BUILTIN\Administrators:(F)`, `NT AUTHORITY\SYSTEM:(F)`, `IIS AppPool\OfficeBooking:(R)` (or the gMSA), and
nothing else. If somebody changed it, re-run the installer – it resets the ACLs. When the app pool identity changes,
the installer removes the previous identity's access.

**What is logged at every start** (log file, **Admin → System logs**, module `Security`, action `Startup`):

- `Global Admin AD groups from server configuration: …` (Information) or `No Global Admin AD groups in server
  configuration`.
- `Bootstrap Global Admins configured: … – effective only while no user holds a Global Admin assignment` (**Warning**).

An unexpected group or bootstrap entry there means the file was changed – find out who (Windows Security log with
file auditing, change management). Consider alerting on that Warning. Whoever can write the file already
controls the server (binaries, connection string), so the file adds no new attack path; the ACLs, the start-up log and
running on the internal network only are the mitigations (ADR-025).

Other secrets on the server:

- The **migration password** is used once by the installer and not stored.
- **Data Protection keys** (antiforgery tokens, cookies) live in the app pool identity's user profile, encrypted with
  DPAPI (the installer sets `loadUserProfile`). Fine for one server; several servers behind a load balancer would need
  a shared key store (not supported yet).
- SMTP password, if any: see the e-mail section (settings file or app pool environment variable).

## 9. Recovering admin access

Global Admin always comes from **three** sources: the AD groups in the server configuration, Global Admin groups and
users assigned in the application (database), and – only while no user holds a database assignment – bootstrap users
in the configuration. The application refuses to remove the last way to Global Admin, but access can still be lost
(the AD group was deleted or emptied, the only admins left the company).

As an administrator on the IIS server:

1. Point the configuration at a group you are a member of (or create one):

   ```powershell
   .\Install-OfficeBooking.ps1 -HostName booking.company.example -CertificateThumbprint <thumbprint> `
       -SkipMigrations -GlobalAdminGroups 'OB-GlobalAdmins'
   ```

   The installer restarts the app pool, so the change applies immediately (no 10-minute cache).
   Without a usable group: `-BootstrapGlobalAdmins 'DOMAIN\jdoe'` – works only if **no active user** has a Global Admin
   assignment in the database; otherwise use the group route.
2. Sign in, fix the roles in **Admin → Users & roles** (the change is audited).
3. Remove temporary entries: re-run with the intended `-GlobalAdminGroups` and `-BootstrapGlobalAdmins @()`.

Without access to the server, nobody can become Global Admin – by design.

## 10. Troubleshooting

| Symptom | Cause / what to check |
|---------|-----------------------|
| HTTP 500.19, "configuration data is invalid" | Hosting Bundle missing or installed before IIS (repair it), or someone added `<authentication>` to `web.config` (locked section – remove it). |
| HTTP 500.30 / 500.31, "failed to start" | Start-up error: Windows **Application** event log (source *IIS AspNetCore Module V2*) and `data\logs`. Typical: no connection string / settings file not readable by the app pool, a required e-mail setting missing, wrong `Directory:Provider`. |
| HTTP 503 from IIS | App pool stopped (crashed repeatedly → rapid-fail protection). Event log, then `Start-WebAppPool OfficeBooking`. |
| `/health` returns 503 | The database is unreachable: `pg_hba.conf`, firewall, password, `SSL Mode` (certificate trust / name). |
| Users get a sign-in prompt | Site not in the Local intranet zone, or Kerberos fails and NTLM is blocked. |
| A script or tool gets 401 with valid Windows credentials, browsers work | Extended Protection (`-ExtendedProtection Allow`, default): the client sends a wrong channel binding – Windows `curl.exe --negotiate` does. Use PowerShell `Invoke-WebRequest -UseDefaultCredentials` / .NET, or re-run the installer with `-ExtendedProtection None`. |
| Old clients cannot connect (TLS handshake error) | The binding refuses TLS 1.0/1.1 (default). Update the client; `-LegacyTls Allow` only as a stop-gap. |
| Kerberos not used (NTLM in event 4624) | SPN missing or duplicate (`setspn -Q HTTP/booking.company.example`), gMSA without `useAppPoolCredentials` (re-run installer), clock skew. `klist` on the client shows the `HTTP/` ticket. |
| 403 "Access denied" for a user | No booking access to any site (Admin → Site bookings → who can book) or the page needs an admin role. Role changes need up to 10 minutes. |
| No Admin menu for a member of the Global Admin group | Group name in the configuration (start-up log), nested group membership via LDAP, `Directory:Domain`, 10-minute cache. |
| A new AD group member is missing on the people / team / attendance pages | Group members are cached per server for `Directory:GroupMemberCacheDuration` (default 5 minutes; Group Managers' rights up to 15 minutes). |
| Log says `Reference data check failed …` | The database was not reachable at start-up; the app retries. Built-in policy defaults apply meanwhile. |

## 11. HTTP headers (IIS)

The app's `web.config` removes IIS's `Server` and `X-Powered-By` headers (IIS 10+, `removeServerHeader`); the app itself
sends the security headers (CSP, HSTS, nosniff, …, ADR-057). Do not add these headers again in the IIS site's
"HTTP Response Headers" or `customHeaders`: IIS then sends every header twice on the app's responses (checked in
the lab, T36j) and two CSP headers are combined by browsers – a static one would block the app's scripts. The few
error pages IIS answers on its own before the app runs (request filtering, e.g. `/web.config` → 404) therefore come
without these headers; they are static and contain no user data (PT-022, accepted – ADR-073). The site must be
reached over HTTPS: forms refuse plain HTTP (Secure antiforgery cookie).

### TLS and Windows authentication hardening

The installer hardens **its own binding and site** and never changes server-wide settings (ADR-073):

| Setting | Default | Parameter | Effect |
|---------|---------|-----------|--------|
| Legacy TLS | refused | `-LegacyTls Disable` or `Allow` | Binding flag "Disable legacy TLS" (`sslFlags` 64 + `netsh … disablelegacytls`): TLS 1.0/1.1 are refused and, on Windows Server 2022, only TLS 1.2 AEAD suites (ECDHE/DHE + AES-GCM) and TLS 1.3 remain – no 3DES or CBC. Needs Windows Server 2022 (IIS 10.0.20348) or later; on older IIS the installer warns and leaves the server default. |
| Extended Protection | `Allow` | `-ExtendedProtection Allow`, `Require` or `None` | Channel binding for Windows authentication: a token relayed from another TLS connection is refused. Browsers on Windows and .NET/PowerShell send the binding; Windows `curl.exe --negotiate` sends a wrong one and gets 401 (use `None` if such a client must work). `Require` also refuses clients without channel binding. |

The choice is stored in `config\appsettings.Server.json` (section `Installer`, read only by the installer), so updates
keep it; an installation from before T36j is hardened by its next update.

Server-wide hardening is the server owner's decision and also affects other sites on the server:

- **Schannel:** disable TLS 1.0/1.1 and the 3DES/CBC suites for the whole server (registry
  `SCHANNEL\Protocols`, `Disable-TlsCipherSuite`; reboot) – needed on Windows Server 2019, where the binding flag is
  missing.
- **NTLM:** the site offers Negotiate (Kerberos, with NTLM fallback inside it) and NTLM. Using the provider
  `Negotiate:Kerberos` did **not** stop NTLM logons with IIS kernel-mode authentication (tested in the lab, T36j). To
  refuse NTLM, use the policy *Network security: Restrict NTLM: Incoming NTLM traffic* on the server once every client
  gets a Kerberos ticket for `HTTP/<host name>` (event 4624 shows the package in use).

## 12. Monthly report e-mail (SMTP)

Users opt in per site on **Administration → Monthly report** (card "Monthly e-mail"). On the first open day of each
month at 07:00 (site time) the server e-mails each subscriber **one link per site** to last month's report. The e-mail
holds no report data: the recipient signs in with Windows authentication when opening the link, and the rights are
checked then (ADR-055, ADR-056).

The e-mail is **off** until you enable it. Opting in works either way; the card tells users when the server does not
send e-mail yet.

The same switch and SMTP settings also send the **public holiday reminder** (T33): Global Admins who tick "E-mail me" on
**Administration → Public holidays** get one e-mail when a calendar that a site uses has no holidays for next year
(from 1 October) or the current year.

### What you need

- An SMTP server that accepts mail from the IIS server – usually an internal relay (for example an Exchange receive
  connector that allows the app server's IP address) or a mail provider's submission port.
- A sender address, for example `no-reply@company.example`.
- The app's public address as users type it, for example `https://booking.company.example/` (include a virtual
  directory if the app is installed under one). The links in the e-mail are built from it.
- Outbound network access from the app server to the SMTP server (port 25, 587 or 465).
- Users need an e-mail address in AD (`mail` attribute); users without one are skipped and see a warning on the card.

### Configure it on the server

The installer (`Install-OfficeBooking.ps1`) **rewrites** `appsettings.Server.json` on every run, so the e-mail settings
live in their own file next to it, which the installer never touches:

1. Copy `appsettings.Email.example.json` from the installation package (or `deploy/` in the repository) to
   `<InstallRoot>\config\appsettings.Email.json` (default `C:\inetpub\OfficeBooking\config\appsettings.Email.json`).
2. Fill in your values (see the table below) and keep `"Enabled": true`.
3. Recycle the app pool (`Restart-WebAppPool OfficeBooking` or IIS Manager). The settings are read at start-up.
4. Check the start-up: if a required setting is missing or invalid, the app does not start and the error (Windows event
   log / the log file) lists every problem, e.g. `'Smtp:Host' is required to send e-mail.`

The file inherits the ACL of the `config` folder (administrators and SYSTEM full control, the app pool identity read
only); check with `icacls <file>`. Delete the file or set `"Enabled": false` to switch the e-mail off.

```json
{
  "ReportMail": {
    "Enabled": true,
    "BaseUrl": "https://booking.company.example/"
  },
  "Smtp": {
    "Host": "smtp.company.example",
    "Port": 25,
    "Security": "Auto",
    "FromAddress": "no-reply@company.example",
    "FromName": ""
  }
}
```

**Password (only when the SMTP server requires sign-in).** Prefer a relay that accepts the app server without a
password. If sign-in is needed, use a dedicated service mailbox and either

- put `"Username"` and `"Password"` in the `Smtp` section of `appsettings.Email.json` (protected by the folder ACL
  above), or
- keep the password out of files and set it as an environment variable on the app pool (stored in IIS's
  `applicationHost.config`, readable by administrators only):

  ```powershell
  $appcmd = "$env:windir\system32\inetsrv\appcmd.exe"
  & $appcmd set config -section:system.applicationHost/applicationPools "/+[name='OfficeBooking'].environmentVariables.[name='Smtp__Password',value='<password>']" /commit:apphost
  ```

  Environment variables override the files (`Smtp__Host`, `ReportMail__Enabled`, … work the same way).

Never commit real host names, addresses or passwords to the repository – the files in `deploy/` hold placeholders only.

### Settings

| Setting | Default | Meaning |
|---------|---------|---------|
| `ReportMail:Enabled` | `false` | Sends the e-mails. When `true`, missing or invalid settings stop the start-up with a list of the problems. |
| `ReportMail:BaseUrl` | – | The app's public address as users open it (absolute `https://` or `http://`, no query string). |
| `ReportMail:SendTime` | `07:00` | Local time of each site on the first open day (Mon–Fri; every day if the site's policy allows weekends). |
| `ReportMail:CatchUpWindow` | `2.00:00:00` | How long after the send time links are still sent (covers downtime and retries). |
| `ReportMail:MaxAttempts` | `5` | Attempts per recipient and month; giving up logs an Error. |
| `ReportMail:RetryDelay` | `00:30:00` | Wait between attempts. |
| `ReportMail:InitialDelay` / `Interval` | `00:02:00` / `00:15:00` | When the job first checks after start-up, and how often. |
| `Smtp:Host` | – | SMTP server name or IP address. |
| `Smtp:Port` | `25` | 25 = relay, 587 = submission with STARTTLS, 465 = TLS from the start. |
| `Smtp:Security` | `Auto` | `Auto` (TLS on 465, otherwise STARTTLS if the server offers it), `StartTls` (required), `SslOnConnect`, `None` (plain – only on a trusted internal network). Certificates are validated against the server's trust store. |
| `Smtp:Username` / `Password` | – | Only for a server that needs sign-in; leave out for a relay. |
| `Smtp:FromAddress` / `FromName` | – / empty | Sender. The SMTP server must allow the app to send as this address. An empty `FromName` uses the app name from System settings → Branding (T31). |
| `Smtp:Timeout` | `00:00:30` | Per connection. |

### Typical setups

| SMTP server | `Port` | `Security` | Sign-in |
|-------------|--------|------------|---------|
| Internal relay / Exchange receive connector that allows the app server | 25 | `Auto` (or `None` if the relay has no TLS) | none |
| Mail provider / Exchange with authenticated submission | 587 | `StartTls` | `Username` + `Password` of a service mailbox |
| Provider that only offers implicit TLS | 465 | `SslOnConnect` | `Username` + `Password` |

Microsoft 365: authenticated SMTP (`smtp.office365.com`, port 587) must be allowed for the sending mailbox and is often
switched off by tenant policy – a connector-based relay is usually the better choice. Ask your mail administrator.

### Check that it works

- **Send a test e-mail:** as a Global Admin open **Administration → System settings**. The card "E-mail (SMTP)" shows
  the server, the sender, whether the monthly e-mail is on and any configuration problems; **Send test e-mail** sends a
  short message without data to your own AD address and shows the SMTP server's error if it fails. It works also while
  `ReportMail:Enabled` is still `false`, so you can test the `Smtp` section first and switch the report e-mail on after.
- Start-up validates the settings but does not connect to the server. The first real report e-mail goes out on the next
  first open day of a month (07:00 site time) – opt in yourself beforehand to receive it.
- Every run that sends something writes Information entries in the system log (Administration → Logs, module
  `Reports`, action `SendReportMail`): `Report e-mail sent to user …` and `Report e-mail run: n sent, n failed, n skipped`.
  Logs name user ids, never e-mail addresses.
- The table `report_mail_deliveries` has one row per recipient, site and month with `status` (`Sent`, `Failed`,
  `Skipped`), `attempts` and `last_error`.
- If the app runs on several servers, enable the e-mail on **one** of them only.

| Symptom (log) | Likely cause |
|---------------|--------------|
| App does not start; the message lists `ReportMail:` / `Smtp:` settings | A required value is missing or invalid – fix the file and recycle the app pool. |
| `Report e-mail … failed (attempt n of 5)` with a socket or timeout error | Firewall, wrong host or port. |
| … with an authentication error | Wrong user name or password, or sign-in not allowed for the mailbox. |
| … with a certificate error | The SMTP server's certificate is not trusted by the app server – fix the certificate or the trust store (validation cannot be switched off). |
| … with `5.7.x` / relay denied | The relay does not accept the app server's IP address or the sender address. |
| `… skipped …: The user has no e-mail address.` | The user's AD account has no `mail` attribute. |
| `… the user may no longer open the report` | The user lost the role for that site after opting in. |

### Try it in development

Run any local SMTP test server that listens on `localhost` (for example smtp4dev or Mailpit) and start the app with
environment variables – nothing reaches real recipients:

```powershell
$env:ReportMail__Enabled = 'true'
$env:ReportMail__BaseUrl = 'http://localhost:5094/'
$env:ReportMail__InitialDelay = '00:00:20'   # first check 20 s after start
$env:ReportMail__Interval = '00:00:30'
$env:Smtp__Host = '127.0.0.1'; $env:Smtp__Port = '1025'; $env:Smtp__Security = 'None'
$env:Smtp__FromAddress = 'no-reply@company.example'
$env:Directory__Provider = 'Fake'            # fictional users with e-mail addresses
dotnet run --project src/OfficeBooking.Web
```

Opt in as a seeded admin (for example `DOMAIN\test.siteadmin.alpha` in the user switcher). The e-mail is only sent
within `CatchUpWindow` after the first open day of the current month; on other days set
`$env:ReportMail__CatchUpWindow = '31.00:00:00'` to get last month's link right away.
