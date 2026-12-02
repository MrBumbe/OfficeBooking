using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Common.Branding;
using OfficeBooking.Application.Common.Email;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Holidays;

namespace OfficeBooking.Application.Holidays;

/// <summary>
/// The holiday reminder e-mail (T33, ADR-063): when a calendar that an active site uses has no entries for the current
/// year – or, from 1 October, for next year – every Global Admin who opted in gets one e-mail per missing year with the
/// calendars to fill and a link to the Holiday calendars page. Runs with the report e-mail job (same switch
/// <c>ReportMail:Enabled</c>, same SMTP settings); the recipient's Global Admin right is resolved like at sign-in.
/// </summary>
public interface IHolidayReminderService
{
    Task<ReportMailRunResult> RunAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IHolidayReminderService"/>
public sealed partial class HolidayReminderService(
    IAppDbContext db,
    IUserAccessResolver accessResolver,
    IEmailSender sender,
    IBrandingProvider branding,
    IOptions<ReportMailOptions> options,
    IClock clock,
    ILogger<HolidayReminderService> logger) : IHolidayReminderService
{
    public const string Module = "Holidays";
    public const string Action = "SendHolidayReminder";

    /// <summary>The Holiday calendars page relative to the app's base address.</summary>
    public const string PagePath = "Admin/Holidays";

    public const string NoAddress = "The user has no e-mail address.";
    public const string Inactive = "The user is deactivated.";
    public const string NotGlobalAdmin = "The user is no longer a Global Admin.";

    public async Task<ReportMailRunResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var now = clock.UtcNow;
        var missing = await HolidayCoverage.FindMissingAsync(db, DateOnly.FromDateTime(now.UtcDateTime), cancellationToken).ConfigureAwait(false);
        if (missing.Count == 0)
        {
            return ReportMailRunResult.Nothing;
        }

        var subscribers = await db.HolidayReminderSubscriptions.AsNoTracking().Select(s => s.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (subscribers.Count == 0)
        {
            return ReportMailRunResult.Nothing;
        }

        var years = missing.Select(m => m.Year).Distinct().ToList();
        var deliveries = (await db.HolidayReminderDeliveries
                .Where(d => subscribers.Contains(d.UserId) && years.Contains(d.Year))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .ToDictionary(d => (d.UserId, d.Year));
        var users = await db.Users.AsNoTracking()
            .Where(u => subscribers.Contains(u.Id))
            .Select(u => new { u.Id, u.ObjectSid, u.DomainUsername, u.DisplayName, u.IsActive, u.Email })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        int sent = 0, failed = 0, skipped = 0;
        foreach (var user in users)
        {
            var due = years
                .Where(y => !deliveries.TryGetValue((user.Id, y), out var d) || d.IsRetryDue(now, settings.MaxAttempts, settings.RetryDelay))
                .ToList();
            if (due.Count == 0)
            {
                continue;
            }

            string? skip = !user.IsActive ? Inactive : string.IsNullOrWhiteSpace(user.Email) ? NoAddress : null;
            if (skip is null)
            {
                try
                {
                    var access = await accessResolver.ResolveAsync(
                            new ProvisionedUser(user.Id, user.ObjectSid, user.DomainUsername, user.DisplayName, user.IsActive), cancellationToken)
                        .ConfigureAwait(false);
                    skip = new UserAccessScope(access).IsGlobalAdmin ? null : NotGlobalAdmin;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    // Directory or database unavailable: nothing recorded, the next run tries again.
                    LogRightsUnresolved(ex, user.Id);
                    failed++;
                    continue;
                }
            }

            foreach (var year in due)
            {
                var delivery = Delivery(user.Id, year);
                if (skip is not null)
                {
                    delivery.MarkSkipped(now, skip);
                    LogSkipped(user.Id, year, skip);
                    skipped++;
                    continue;
                }

                try
                {
                    var appName = (await branding.GetAsync(cancellationToken).ConfigureAwait(false)).Name;
                    var message = BuildMessage(user.Email!, user.DisplayName, year, [.. missing.Where(m => m.Year == year)], settings.BaseUri(), appName);
                    await sender.SendAsync(message, cancellationToken).ConfigureAwait(false);
                    delivery.MarkSent(now);
                    LogSent(user.Id, year);
                    sent++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    delivery.RecordFailure(now, $"{ex.GetType().Name}: {ex.Message}");
                    LogSendFailed(ex, user.Id, year, delivery.Attempts, settings.MaxAttempts);
                    failed++;
                }
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (UniqueConstraintViolationException ex)
            {
                LogConcurrentRun(ex, user.Id);
            }
        }

        if (sent + failed + skipped > 0)
        {
            LogRun(sent, failed, skipped);
        }

        return new ReportMailRunResult(sent, failed, skipped);

        HolidayReminderDelivery Delivery(Guid userId, int year)
        {
            if (!deliveries.TryGetValue((userId, year), out var delivery))
            {
                delivery = HolidayReminderDelivery.Create(userId, year);
                db.HolidayReminderDeliveries.Add(delivery);
                deliveries[(userId, year)] = delivery;
            }

            return delivery;
        }
    }

    /// <summary>The reminder e-mail: plain text + HTML, names HTML-encoded, only a link – no booking data.</summary>
    public static EmailMessage BuildMessage(
        string toAddress, string toName, int year, IReadOnlyList<MissingHolidayYear> calendars, Uri baseUri, string appName)
    {
        ArgumentNullException.ThrowIfNull(calendars);
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(appName);
        var inv = CultureInfo.InvariantCulture;
        var link = new Uri(baseUri, PagePath).AbsoluteUri;
        var subject = $"{appName}: public holidays for {year} are missing";

        var text = new StringBuilder()
            .Append(inv, $"Hello {toName},\r\n\r\n")
            .Append(inv, $"These holiday calendars are used by sites but have no holidays for {year} yet:\r\n\r\n");
        foreach (var calendar in calendars)
        {
            text.Append(inv, $"- {calendar.CalendarName} (used by {string.Join(", ", calendar.SiteNames)})\r\n");
        }

        text.Append(inv, $"\r\nGenerate or import the year on the Holiday calendars page: {link}\r\n")
            .Append("Until then, nobody is warned when they book a desk on a public holiday.\r\n\r\n")
            .Append("You get this e-mail because you asked for it on the Holiday calendars page; untick it there to stop it.\r\n")
            .Append(inv, $"\r\n{appName}\r\n");

        var html = new StringBuilder()
            .Append("<!DOCTYPE html><html><body style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#212529\">")
            .Append(inv, $"<p>Hello {WebUtility.HtmlEncode(toName)},</p>")
            .Append(inv, $"<p>These holiday calendars are used by sites but have no holidays for {year} yet:</p><ul>");
        foreach (var calendar in calendars)
        {
            html.Append(inv, $"<li>{WebUtility.HtmlEncode(calendar.CalendarName)} <span style=\"color:#6c757d\">(used by {WebUtility.HtmlEncode(string.Join(", ", calendar.SiteNames))})</span></li>");
        }

        html.Append(inv, $"</ul><p>Generate or import the year on the <a href=\"{WebUtility.HtmlEncode(link)}\">Holiday calendars</a> page. ")
            .Append("Until then, nobody is warned when they book a desk on a public holiday.</p>")
            .Append("<p style=\"color:#6c757d;font-size:12px\">You get this e-mail because you asked for it on the Holiday calendars page; untick it there to stop it.</p>")
            .Append(inv, $"<p style=\"color:#6c757d;font-size:12px\">{WebUtility.HtmlEncode(appName)}</p>")
            .Append("</body></html>");

        return new EmailMessage(toAddress, toName, subject, text.ToString(), html.ToString());
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Holiday reminder for {Year} sent to user {TargetUserId}")]
    private partial void LogSent(Guid targetUserId, int year);

    [LoggerMessage(Level = LogLevel.Information, Message = "Holiday reminder run: {Sent} sent, {Failed} failed, {Skipped} skipped")]
    private partial void LogRun(int sent, int failed, int skipped);

    [LoggerMessage(Level = LogLevel.Information, Message = "Holiday reminder for {Year} to user {TargetUserId} skipped: {Reason}")]
    private partial void LogSkipped(Guid targetUserId, int year, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Holiday reminder to user {TargetUserId} postponed: the user's rights could not be resolved")]
    private partial void LogRightsUnresolved(Exception exception, Guid targetUserId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Holiday reminder for {Year} to user {TargetUserId} failed (attempt {Attempt} of {MaxAttempts})")]
    private partial void LogSendFailed(Exception exception, Guid targetUserId, int year, int attempt, int maxAttempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Holiday reminder deliveries of user {TargetUserId} were recorded concurrently by another run")]
    private partial void LogConcurrentRun(Exception exception, Guid targetUserId);
}
