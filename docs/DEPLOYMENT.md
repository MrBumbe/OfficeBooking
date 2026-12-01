# Deployment

The full IIS deployment guide is task T24. Until then, the install script and its help are described in the README
("Deployment (IIS)") and ADR-028. This file collects the settings that features need on a server.

## HTTP headers (IIS)

The app's `web.config` removes IIS's `Server` and `X-Powered-By` headers (IIS 10+, `removeServerHeader`); the app itself
sends the security headers (CSP, HSTS, nosniff, …, ADR-057). Do not add these headers again in the IIS site's
"HTTP Response Headers" – duplicate CSP headers are combined by browsers and only get stricter. The site must be
reached over HTTPS: forms refuse plain HTTP (Secure antiforgery cookie).

## Monthly report e-mail (SMTP)

Users opt in per site on **Administration → Monthly report** (card "Monthly e-mail"). On the first open day of each
month at 07:00 (site time) the server e-mails each subscriber **one link per site** to last month's report. The e-mail
holds no report data: the recipient signs in with Windows authentication when opening the link, and the rights are
checked then (ADR-055, ADR-056).

The e-mail is **off** until you enable it. Opting in works either way; the card tells users when the server does not
send e-mail yet.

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
    "FromName": "Desk booking"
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
| `Smtp:FromAddress` / `FromName` | – / `Desk booking` | Sender. The SMTP server must allow the app to send as this address. |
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
