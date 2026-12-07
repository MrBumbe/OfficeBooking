# Demo login + Cloudflare quick tunnel (PoC test)

> Temporary. For the external PoC test only (ADR-023, ADR-044) – never on the production intranet installation.
> Real host names, accounts and passwords belong in `.local/`, never in this repository.

Testers outside the domain open a public `https://<random>.trycloudflare.com` address, sign in on `/templogin` with a
local demo account and use the app as usual. The internal host name keeps Windows authentication only.

```
browser ──https──▶ Cloudflare edge ──(outbound tunnel)──▶ cloudflared (LOCAL SERVICE, firewalled)
                                                           └─▶ http://127.0.0.1:8081 ─▶ IIS site OfficeBooking-Demo
                                                               (anonymous only, own app pool, same app folder)
```

The tunnel never reaches the intranet site `OfficeBooking`, which has Windows authentication (ADR-069): IIS would
answer an NTLM handshake from the internet with the AD domain and server names and check AD passwords.

All scripts are in `deploy/` and part of the package (`artifacts/package`). Run them on the IIS server as administrator
in Windows PowerShell 5.1 (except step 1, which runs anywhere).

## 1. Create demo accounts (any machine)

```powershell
$accounts = @(
    ./New-DemoLoginAccount.ps1 -Username demo.user1       -DisplayName 'Demo User 1'       -Rid 1001
    ./New-DemoLoginAccount.ps1 -Username demo.siteadmin   -DisplayName 'Demo Site Admin'   -Rid 1002
    ./New-DemoLoginAccount.ps1 -Username demo.globaladmin -DisplayName 'Demo Global Admin' -Rid 1003
)
$accounts | Format-Table Username, Password        # hand out over a separate channel - shown only now
ConvertTo-Json -InputObject @($accounts | Select-Object Username, DisplayName, PasswordHash, Sid) |
    Set-Content -Encoding ascii demo-accounts.json   # hashes only
```

Keep the SIDs when you renew a password (the SID is the user key in the app).

## 2. Enable the demo login

```powershell
./Set-DemoLogin.ps1 -AccountsFile C:\Stage\demo-accounts.json -ExpiresAt '2026-12-20T18:00:00Z' -Hosts '*.trycloudflare.com'
Remove-Item C:\Stage\demo-accounts.json
```

Writes `<InstallRoot>\config\appsettings.DemoLogin.json` (ACL: administrators/SYSTEM full, app pool read) and recycles
the app pool. Invalid configuration stops the app from starting (check the log). The end date is mandatory; after it,
logins and sessions stop automatically.

## 3. Install and start the tunnel

Download `cloudflared-windows-amd64.exe` from the official GitHub releases of cloudflare/cloudflared (the script checks
the Cloudflare Authenticode signature), then:

```powershell
./DemoTunnel.ps1 -Action Install -CloudflaredExe C:\Stage\cloudflared.exe   # binding, firewall, scheduled task
./DemoTunnel.ps1 -Action Start                                              # prints https://<random>.trycloudflare.com
./DemoTunnel.ps1 -Action Status
./DemoTunnel.ps1 -Action Stop
```

What `Install` sets up (and `Uninstall` removes):

| Piece | Setting |
|-------|---------|
| IIS site `OfficeBooking-Demo` | Physical path = the intranet site's app folder; **one** binding `http 127.0.0.1:8081` (loopback, not reachable from the network); anonymous authentication only (Windows/Basic/Digest off); `httpErrors errorMode=Custom` (tunnel requests come from 127.0.0.1 – "detailed local only" would show IIS detail pages) |
| App pool `OfficeBooking-Demo` | No Managed Code, `ApplicationPoolIdentity`; environment: same `OFFICEBOOKING_SETTINGS_FILE`, `DemoLogin__DedicatedSite=true` (no Windows authentication in the app, other hosts → 404 except `/health`), `Retention__Enabled`/`ReportMail__Enabled`/`Database__EnsureReferenceData=false` (the intranet pool runs the jobs), log file `<log folder>\demo\officebooking-demo-.log` |
| Folder permissions | Demo pool identity: read on app + config (incl. the settings files), modify on `<log folder>\demo` only. Explicit entries – the installer keeps them |
| Old binding | Removes `http 127.0.0.1:8081` from the `OfficeBooking` site (earlier versions of the script put it there) |
| Tool folder | `C:\OfficeBookingTunnel` – administrators/SYSTEM full, `LOCAL SERVICE` read (+ modify on `logs`) |
| Scheduled task | `OfficeBooking demo tunnel`, runs `cloudflared tunnel --url http://127.0.0.1:8081` as `LOCAL SERVICE`, no trigger (manual start), no time limit |
| Firewall (group `OfficeBooking demo tunnel`) | cloudflared outbound blocked to 10/8, 172.16/12, 192.168/16, 100.64/10, 169.254/16, 224/4, fc00::/7, fe80::/10 – except the configured DNS servers, which are reachable on port 53 only; all inbound blocked |

`Install`, `Start` and `Status` end with a **self-check** on the server: `/health` 200 and no Windows authentication
challenge for an NTLM probe (with and without the demo host name); `Start` refuses to start the tunnel if it fails.

`Install-OfficeBooking.ps1` and the updater stop and start the demo pool together with the intranet pool (same app
files); `Set-DemoLogin.ps1` gives the demo pool read access to `appsettings.DemoLogin.json` and recycles both pools.
Role changes made on the intranet site reach a signed-in demo user after the user cache expires (10 minutes) – the two
pools have separate memory caches.

Every start gets a **new** address – send the testers the new link. Cloudflare rate-limits creating quick tunnels
(HTTP 429 in `C:\OfficeBookingTunnel\logs\cloudflared.log` or when run interactively); wait and try again.

## 4. Roles for demo users

A demo user is created in the app on first sign-in. Grant roles like for anyone else: an existing Global Admin opens
*Admin → Users*, searches `demo` and grants Global Admin / Site Admin / Site Manager.

## 5. Checks

- From outside: `https://<address>/` → redirect to `/templogin`; `/Dev/Impersonate` → 404.
- Internal host: `/templogin` → 404, pages still answer `401 WWW-Authenticate: Negotiate`.
- On the server: `./DemoTunnel.ps1 -Action Status` (self-check: no NTLM challenge on `127.0.0.1:8081`).
- Log: `Demo login succeeded/failed …` entries (Identity/DemoLogin) in the System Logs portal.

## 6. Switch off (after the PoC – T17d)

```powershell
./DemoTunnel.ps1 -Action Uninstall
./Set-DemoLogin.ps1 -Disable
```

`Uninstall` also removes the demo site, its app pool and its folder permissions (the demo log folder is kept).
Then deactivate the demo users in *Admin → Users*. The code stays in the product, disabled.
