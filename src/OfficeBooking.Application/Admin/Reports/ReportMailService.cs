using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Branding;
using OfficeBooking.Application.Common.Email;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Policies;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Reports;

namespace OfficeBooking.Application.Admin.Reports;

/// <summary>Counts of one run of <see cref="IReportMailService"/> (e-mails, not links).</summary>
/// <param name="Sent">E-mails the SMTP server accepted.</param>
/// <param name="Failed">E-mails that failed (retried later while attempts and the catch-up window last).</param>
/// <param name="Skipped">Links not sent: no e-mail address, deactivated user or no right to the report any more.</param>
public sealed record ReportMailRunResult(int Sent, int Failed, int Skipped)
{
    public static readonly ReportMailRunResult Nothing = new(0, 0, 0);
}

/// <summary>
/// Sends the monthly report links (T30, ADR-056) to the users who subscribed: one e-mail per recipient with a link per
/// due site. A site is due on its first open day of the month at <see cref="ReportMailOptions.SendTime"/> (site-local)
/// for the month before, until <see cref="ReportMailOptions.CatchUpWindow"/> has passed. The recipient's rights are
/// resolved like at sign-in (assignments and AD groups) – a site the recipient may no longer open a report for is left
/// out. Every link is recorded in <c>report_mail_deliveries</c>, so it is sent once; failures are retried.
/// </summary>
public interface IReportMailService
{
    Task<ReportMailRunResult> RunAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IReportMailService"/>
public sealed partial class ReportMailService(
    IAppDbContext db,
    IUserAccessResolver accessResolver,
    IEmailSender sender,
    IBrandingProvider branding,
    IOptions<ReportMailOptions> options,
    IClock clock,
    ILogger<ReportMailService> logger) : IReportMailService
{
    public const string Module = "Reports";
    public const string Action = "SendReportMail";

    /// <summary>Skip reasons stored in <see cref="ReportMailDelivery.LastError"/>.</summary>
    public const string NoAddress = "The user has no e-mail address.";
    public const string Inactive = "The user is deactivated.";
    public const string NotAllowed = "The user may not open the report of this site.";

    public async Task<ReportMailRunResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var now = clock.UtcNow;
        var due = await DueSitesAsync(settings, now, cancellationToken).ConfigureAwait(false);
        if (due.Count == 0)
        {
            return ReportMailRunResult.Nothing;
        }

        var dueIds = due.Keys.ToList();
        var subscriptions = await db.ReportSubscriptions.AsNoTracking()
            .Where(s => dueIds.Contains(s.SiteId))
            .Select(s => new { s.UserId, s.SiteId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (subscriptions.Count == 0)
        {
            return ReportMailRunResult.Nothing;
        }

        var months = due.Values.Select(d => d.Month).Distinct().ToList();
        var deliveries = (await db.ReportMailDeliveries
                .Where(d => dueIds.Contains(d.SiteId) && months.Contains(d.Month))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .ToDictionary(d => (d.UserId, d.SiteId, d.Month));

        var pending = subscriptions
            .Where(s => !deliveries.TryGetValue((s.UserId, s.SiteId, due[s.SiteId].Month), out var d)
                        || d.IsRetryDue(now, settings.MaxAttempts, settings.RetryDelay))
            .GroupBy(s => s.UserId, s => due[s.SiteId])
            .ToList();
        if (pending.Count == 0)
        {
            return ReportMailRunResult.Nothing;
        }

        var userIds = pending.Select(g => g.Key).ToList();
        var users = await db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new Recipient(u.Id, u.ObjectSid, u.DomainUsername, u.DisplayName, u.IsActive, u.Email))
            .ToDictionaryAsync(u => u.Id, cancellationToken)
            .ConfigureAwait(false);

        int sent = 0, failed = 0, skipped = 0;
        foreach (var group in pending)
        {
            var user = users[group.Key];
            var links = group.OrderBy(l => l.SiteName, StringComparer.CurrentCultureIgnoreCase).ToList();
            var outcome = await SendToAsync(user, links, deliveries, settings, now, cancellationToken).ConfigureAwait(false);
            sent += outcome.Sent;
            failed += outcome.Failed;
            skipped += outcome.Skipped;
        }

        LogRun(sent, failed, skipped);
        return new ReportMailRunResult(sent, failed, skipped);
    }

    private async Task<ReportMailRunResult> SendToAsync(
        Recipient user,
        List<ReportMailLink> links,
        Dictionary<(Guid, Guid, DateOnly), ReportMailDelivery> deliveries,
        ReportMailOptions settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!user.IsActive || string.IsNullOrWhiteSpace(user.Email))
        {
            var reason = user.IsActive ? NoAddress : Inactive;
            foreach (var link in links)
            {
                Delivery(user.Id, link).MarkSkipped(now, reason);
            }

            await SaveAsync(user.Id, cancellationToken).ConfigureAwait(false);
            LogSkipped(user.Id, links.Count, reason);
            return new ReportMailRunResult(0, 0, 1);
        }

        IReadOnlyList<ReportSite> allowedSites;
        try
        {
            var access = await accessResolver.ResolveAsync(
                    new ProvisionedUser(user.Id, user.ObjectSid, user.DomainUsername, user.DisplayName, user.IsActive), cancellationToken)
                .ConfigureAwait(false);
            allowedSites = await MonthlyReportService.ListSitesAsync(db, new UserAccessScope(access), user.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Directory or database unavailable: nothing recorded, the next run tries again within the window.
            LogRightsUnresolved(ex, user.Id);
            return new ReportMailRunResult(0, 1, 0);
        }

        var allowed = allowedSites.Select(s => s.Id).ToHashSet();
        var denied = links.Where(l => !allowed.Contains(l.SiteId)).ToList();
        foreach (var link in denied)
        {
            Delivery(user.Id, link).MarkSkipped(now, NotAllowed);
            LogNotAllowed(user.Id, link.SiteId);
        }

        var granted = links.Where(l => allowed.Contains(l.SiteId)).ToList();
        if (granted.Count == 0)
        {
            await SaveAsync(user.Id, cancellationToken).ConfigureAwait(false);
            return new ReportMailRunResult(0, 0, 1);
        }

        var result = new ReportMailRunResult(1, 0, denied.Count > 0 ? 1 : 0);
        try
        {
            var appName = (await branding.GetAsync(cancellationToken).ConfigureAwait(false)).Name;
            var message = ReportMailMessage.Build(user.Email!, user.DisplayName, granted, settings.BaseUri(), appName);
            await sender.SendAsync(message, cancellationToken).ConfigureAwait(false);
            foreach (var link in granted)
            {
                Delivery(user.Id, link).MarkSent(now);
            }

            LogSent(user.Id, granted.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var attempts = 0;
            foreach (var link in granted)
            {
                var delivery = Delivery(user.Id, link);
                delivery.RecordFailure(now, $"{ex.GetType().Name}: {ex.Message}");
                attempts = Math.Max(attempts, delivery.Attempts);
            }

            if (attempts >= settings.MaxAttempts)
            {
                LogGaveUp(ex, user.Id, granted.Count, attempts);
            }
            else
            {
                LogSendFailed(ex, user.Id, granted.Count, attempts, settings.MaxAttempts);
            }

            result = new ReportMailRunResult(0, 1, result.Skipped);
        }

        await SaveAsync(user.Id, cancellationToken).ConfigureAwait(false);
        return result;

        ReportMailDelivery Delivery(Guid userId, ReportMailLink link)
        {
            var key = (userId, link.SiteId, link.Month);
            if (!deliveries.TryGetValue(key, out var delivery))
            {
                delivery = ReportMailDelivery.Create(userId, link.SiteId, link.Month);
                db.ReportMailDeliveries.Add(delivery);
                deliveries[key] = delivery;
            }

            return delivery;
        }
    }

    private async Task SaveAsync(Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueConstraintViolationException ex)
        {
            // Another node recorded the same link at the same time; it will not be sent again.
            LogConcurrentRun(ex, userId);
        }
    }

    /// <summary>Active sites whose e-mail is due now, with the month to report.</summary>
    private async Task<Dictionary<Guid, ReportMailLink>> DueSitesAsync(ReportMailOptions settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var sites = await db.Sites.AsNoTracking()
            .Where(s => s.IsActive)
            .Select(s => new { s.Id, s.Name, s.TimeZoneId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (sites.Count == 0)
        {
            return [];
        }

        var policies = await db.BookingPolicies.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var globalDefault = policies.FirstOrDefault(p => p.SiteId == null);
        var due = new Dictionary<Guid, ReportMailLink>();
        foreach (var site in sites)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(site.TimeZoneId);
            var policy = EffectivePolicy.Choose(policies.FirstOrDefault(p => p.SiteId == site.Id), globalDefault).Policy;
            var (month, sendAt) = ReportMailSchedule.Current(now, zone, policy.AllowWeekends, settings.SendTime);
            if (ReportMailSchedule.IsDue(now, sendAt, settings.CatchUpWindow))
            {
                due[site.Id] = new ReportMailLink(site.Id, site.Name, month);
            }
        }

        return due;
    }

    private sealed record Recipient(Guid Id, string ObjectSid, string DomainUsername, string DisplayName, bool IsActive, string? Email);

    [LoggerMessage(Level = LogLevel.Information, Message = "Report e-mail sent to user {TargetUserId} with {LinkCount} links")]
    private partial void LogSent(Guid targetUserId, int linkCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Report e-mail run: {Sent} sent, {Failed} failed, {Skipped} skipped")]
    private partial void LogRun(int sent, int failed, int skipped);

    [LoggerMessage(Level = LogLevel.Information, Message = "Report e-mail to user {TargetUserId} skipped for {LinkCount} links: {Reason}")]
    private partial void LogSkipped(Guid targetUserId, int linkCount, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Report e-mail link for site {TargetSiteId} not sent to user {TargetUserId}: the user may no longer open the report")]
    private partial void LogNotAllowed(Guid targetUserId, Guid targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Report e-mail to user {TargetUserId} postponed: the user's rights could not be resolved")]
    private partial void LogRightsUnresolved(Exception exception, Guid targetUserId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Report e-mail to user {TargetUserId} with {LinkCount} links failed (attempt {Attempt} of {MaxAttempts}); retrying later")]
    private partial void LogSendFailed(Exception exception, Guid targetUserId, int linkCount, int attempt, int maxAttempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Report e-mail to user {TargetUserId} with {LinkCount} links failed {Attempt} times; giving up for this month")]
    private partial void LogGaveUp(Exception exception, Guid targetUserId, int linkCount, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Report e-mail deliveries of user {TargetUserId} were recorded concurrently by another run")]
    private partial void LogConcurrentRun(Exception exception, Guid targetUserId);
}
