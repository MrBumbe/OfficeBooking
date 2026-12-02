using System.Globalization;
using System.Net;
using System.Text;
using OfficeBooking.Application.Common.Email;

namespace OfficeBooking.Application.Admin.Reports;

/// <summary>
/// When the report e-mail of a site is due (T30, ADR-056, owner decision): on the <b>first open day</b> of the month at
/// <see cref="ReportMailOptions.SendTime"/> in the site's time zone, for the month before. Open days follow the booking
/// policy like the attendance statistics (ADR-054): Monday–Friday, every day when weekends are allowed.
/// </summary>
public static class ReportMailSchedule
{
    /// <summary>First open day of the month that starts on <paramref name="monthStart"/>.</summary>
    public static DateOnly FirstOpenDay(DateOnly monthStart, bool allowWeekends)
    {
        var day = new DateOnly(monthStart.Year, monthStart.Month, 1);
        while (!allowWeekends && day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            day = day.AddDays(1);
        }

        return day;
    }

    /// <summary>
    /// The UTC instant of the site-local <paramref name="day"/> at <paramref name="time"/>. A time that does not exist
    /// (DST jump) moves to the first valid local time after it.
    /// </summary>
    public static DateTimeOffset LocalToUtc(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(15);
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    /// <summary>
    /// The report month whose e-mail belongs to the site's current month (the month before) and when it is sent.
    /// </summary>
    public static (DateOnly ReportMonth, DateTimeOffset SendAtUtc) Current(DateTimeOffset now, TimeZoneInfo zone, bool allowWeekends, TimeOnly sendTime)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        return (monthStart.AddMonths(-1), LocalToUtc(FirstOpenDay(monthStart, allowWeekends), sendTime, zone));
    }

    /// <summary>Within <paramref name="catchUpWindow"/> from <paramref name="sendAtUtc"/>.</summary>
    public static bool IsDue(DateTimeOffset now, DateTimeOffset sendAtUtc, TimeSpan catchUpWindow) =>
        now >= sendAtUtc && now < sendAtUtc + catchUpWindow;
}

/// <summary>A site and month to link to in a report e-mail.</summary>
public sealed record ReportMailLink(Guid SiteId, string SiteName, DateOnly Month);

/// <summary>
/// The text of the report e-mail (T30, ADR-055/056): <b>only links</b> to the report page – no figures, no names, no
/// attachment. The recipient signs in with Windows authentication when opening a link; rights are checked then.
/// </summary>
public static class ReportMailMessage
{
    /// <summary>The report page relative to the app's base address.</summary>
    public const string ReportPath = "Admin/Reports/View";

    /// <summary>The report picker, where the e-mail is switched off.</summary>
    public const string SettingsPath = "Admin/Reports";

    /// <summary>Builds the e-mail. <paramref name="appName"/> is the app name in effect (T31) – subject and closing line.</summary>
    public static EmailMessage Build(string toAddress, string toName, IReadOnlyList<ReportMailLink> links, Uri baseUri, string appName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appName);
        ArgumentNullException.ThrowIfNull(toAddress);
        ArgumentNullException.ThrowIfNull(toName);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(baseUri);
        if (links.Count == 0)
        {
            throw new ArgumentException("At least one link is needed.", nameof(links));
        }

        var months = string.Join(", ", links.Select(l => l.Month).Distinct().Order().Select(MonthLabel));
        var subject = $"{appName}: monthly desk booking report – {months}";
        var settings = new Uri(baseUri, SettingsPath).AbsoluteUri;

        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"Hello {toName},\r\n\r\n")
            .Append(links.Count == 1 ? "The monthly report is ready:\r\n\r\n" : "The monthly reports are ready:\r\n\r\n");
        foreach (var link in links)
        {
            text.Append(CultureInfo.InvariantCulture, $"- {link.SiteName}, {MonthLabel(link.Month)}: {Link(link, baseUri)}\r\n");
        }

        text.Append("\r\nThis e-mail holds only a link. You sign in with your Windows account when you open the report, ")
            .Append("and opening it is recorded in the audit log.\r\n\r\n")
            .Append(CultureInfo.InvariantCulture, $"You get this e-mail because you asked for it on the Monthly report page. To stop it, untick the site there: {settings}\r\n")
            .Append(CultureInfo.InvariantCulture, $"\r\n{appName}\r\n");

        var html = new StringBuilder()
            .Append("<!DOCTYPE html><html><body style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#212529\">")
            .Append(CultureInfo.InvariantCulture, $"<p>Hello {Encode(toName)},</p>")
            .Append(links.Count == 1 ? "<p>The monthly report is ready:</p><ul>" : "<p>The monthly reports are ready:</p><ul>");
        foreach (var link in links)
        {
            html.Append(CultureInfo.InvariantCulture,
                $"<li><a href=\"{Encode(Link(link, baseUri))}\">{Encode(link.SiteName)} – {Encode(MonthLabel(link.Month))}</a></li>");
        }

        html.Append("</ul><p>This e-mail holds only a link. You sign in with your Windows account when you open the report, ")
            .Append("and opening it is recorded in the audit log.</p>")
            .Append(CultureInfo.InvariantCulture,
                $"<p style=\"color:#6c757d;font-size:12px\">You get this e-mail because you asked for it on the <a href=\"{Encode(settings)}\">Monthly report</a> page. To stop it, untick the site there.</p>")
            .Append(CultureInfo.InvariantCulture, $"<p style=\"color:#6c757d;font-size:12px\">{Encode(appName)}</p>")
            .Append("</body></html>");

        return new EmailMessage(toAddress, toName, subject, text.ToString(), html.ToString());
    }

    /// <summary>Absolute link to the report page of a site and month.</summary>
    public static string Link(ReportMailLink link, Uri baseUri)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(baseUri);
        var month = link.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return new Uri(baseUri, $"{ReportPath}?site={link.SiteId:D}&month={month}").AbsoluteUri;
    }

    private static string MonthLabel(DateOnly month) => month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
