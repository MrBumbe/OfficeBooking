# Deployment

The full IIS deployment guide is task T24. Until then, the install script and its help are described in the README
("Deployment (IIS)") and ADR-028. This file collects the settings that features need on a server.

## Monthly report e-mail (T30, ADR-056)

Users opt in per site on **Administration → Monthly report**. On the first open day of each month at 07:00 (site time)
the server e-mails each subscriber **one link per site** to last month's report. The e-mail holds no report data; the
recipient signs in with Windows authentication when opening the link, and the rights are checked then.

The e-mail is **off** until enabled. Put the settings in the server configuration (`appsettings.Server.json`) or in
environment variables (`ReportMail__Enabled`, `Smtp__Password`, ...). Keep the SMTP password out of files in the
repository – use an environment variable on the app pool or a protected configuration file.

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

| Setting | Default | Meaning |
|---------|---------|---------|
| `ReportMail:Enabled` | `false` | Sends the e-mails. When `true`, missing or invalid settings below stop the start-up with a list of the problems. |
| `ReportMail:BaseUrl` | – | The app's public address as users open it, including a virtual directory if any. The links are built from it. |
| `ReportMail:SendTime` | `07:00` | Local time of each site on the first open day (Mon–Fri; every day if the site's policy allows weekends). |
| `ReportMail:CatchUpWindow` | `2.00:00:00` | How long after the send time links are still sent (covers downtime and retries). |
| `ReportMail:MaxAttempts` | `5` | Attempts per recipient and month; giving up logs an Error. |
| `ReportMail:RetryDelay` | `00:30:00` | Wait between attempts. |
| `ReportMail:InitialDelay` / `Interval` | `00:02:00` / `00:15:00` | When the job first checks after start-up, and how often. |
| `Smtp:Host` / `Port` | – / `25` | SMTP server. |
| `Smtp:Security` | `Auto` | `Auto` (TLS on 465, STARTTLS if offered), `None`, `StartTls`, `SslOnConnect`. Certificates are validated against the server's trust store. |
| `Smtp:Username` / `Password` | – | Only for a server that needs sign-in; leave empty for an internal relay that accepts the app server. |
| `Smtp:FromAddress` / `FromName` | – / `Desk booking` | Sender. |
| `Smtp:Timeout` | `00:00:30` | Per connection. |

Notes:

- Recipients' addresses come from AD (`mail`). Users without an address are skipped (shown on the opt-in card).
- If the app runs on several servers, enable the e-mail on **one** of them only.
- The app server needs outbound access to the SMTP server; recipients need network access to the app.
- Check the outcome in the system logs (module `Reports`, action `SendReportMail`) or in the table
  `report_mail_deliveries` (`status`, `attempts`, `last_error`).
