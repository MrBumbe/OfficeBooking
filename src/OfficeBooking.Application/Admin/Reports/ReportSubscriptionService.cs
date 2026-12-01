using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Reports;

namespace OfficeBooking.Application.Admin.Reports;

/// <summary>A site the user may subscribe to and whether they did.</summary>
public sealed record ReportSubscriptionItem(Guid SiteId, string SiteName, bool Subscribed);

/// <summary>The current user's report e-mail settings (T30).</summary>
/// <remarks>
/// <para><c>Email</c>: The user's address from the directory; <c>null</c> = nothing can be sent.</para>
/// <para><c>SendingEnabled</c>: The server sends the e-mail (<see cref="ReportMailOptions.Enabled"/>).</para>
/// <para><c>SendTime</c>: Site-local time on the first open day of the month.</para>
/// <para><c>Sites</c>: Active sites the user may open a report for, by name.</para>
/// </remarks>
public sealed record ReportSubscriptions(string? Email, bool SendingEnabled, TimeOnly SendTime, IReadOnlyList<ReportSubscriptionItem> Sites);

/// <summary>
/// Opt-in to the monthly report e-mail per site (T30, ADR-056, owner decision: opt-in by the user). Only sites the user
/// may open a report for can be chosen; the rights are checked again when the e-mail is sent and when the link is opened.
/// </summary>
public interface IReportSubscriptionService
{
    Task<ReportSubscriptions> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Subscribes the user to exactly <paramref name="siteIds"/> among the sites of <see cref="GetAsync"/> (subscriptions
    /// of sites outside that list are left alone). Forbidden for a site the user may not open a report for.
    /// </summary>
    Task<AdminResult> SaveAsync(IReadOnlyCollection<Guid> siteIds, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IReportSubscriptionService"/>
public sealed partial class ReportSubscriptionService(
    IAppDbContext db,
    IAccessScope scope,
    ICurrentActor actor,
    IOptions<ReportMailOptions> options,
    ILogger<ReportSubscriptionService> logger) : IReportSubscriptionService
{
    public async Task<ReportSubscriptions> GetAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        if (actor.UserId is not { } userId)
        {
            return new ReportSubscriptions(null, settings.Enabled, settings.SendTime, []);
        }

        var email = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.Email)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var sites = await SubscribableSitesAsync(userId, cancellationToken).ConfigureAwait(false);
        var subscribed = await SubscribedSiteIdsAsync(userId, cancellationToken).ConfigureAwait(false);
        return new ReportSubscriptions(
            string.IsNullOrWhiteSpace(email) ? null : email,
            settings.Enabled,
            settings.SendTime,
            [.. sites.Select(s => new ReportSubscriptionItem(s.Id, s.Name, subscribed.Contains(s.Id)))]);
    }

    public async Task<AdminResult> SaveAsync(IReadOnlyCollection<Guid> siteIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(siteIds);
        using var _ = logger.BeginOperation("Reports", "SubscribeReportMail");
        if (actor.UserId is not { } userId)
        {
            return AdminResult.Forbidden();
        }

        var sites = (await SubscribableSitesAsync(userId, cancellationToken).ConfigureAwait(false)).Select(s => s.Id).ToHashSet();
        var wanted = siteIds.ToHashSet();
        var foreign = wanted.Where(id => !sites.Contains(id)).ToList();
        if (foreign.Count > 0)
        {
            LogForbidden(foreign[0]);
            return AdminResult.Forbidden();
        }

        var current = await db.ReportSubscriptions
            .Where(s => s.UserId == userId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var removed = current.Where(s => sites.Contains(s.SiteId) && !wanted.Contains(s.SiteId)).ToList();
        var added = wanted.Where(id => current.All(s => s.SiteId != id)).ToList();
        foreach (var subscription in removed)
        {
            db.ReportSubscriptions.Remove(subscription);
        }

        foreach (var siteId in added)
        {
            db.ReportSubscriptions.Add(ReportSubscription.Create(userId, siteId));
        }

        if (removed.Count > 0 || added.Count > 0)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (UniqueConstraintViolationException)
            {
                // A parallel request (double click) subscribed the same site first – the result is the same.
                return AdminResult.Conflict();
            }
        }

        LogSaved(added.Count, removed.Count);
        return AdminResult.Ok();
    }

    private async Task<List<ReportSite>> SubscribableSitesAsync(Guid userId, CancellationToken cancellationToken) =>
        [.. (await MonthlyReportService.ListSitesAsync(db, scope, userId, cancellationToken).ConfigureAwait(false)).Where(s => s.IsActive)];

    private async Task<HashSet<Guid>> SubscribedSiteIdsAsync(Guid userId, CancellationToken cancellationToken) =>
        [.. await db.ReportSubscriptions.AsNoTracking()
            .Where(s => s.UserId == userId)
            .Select(s => s.SiteId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false)];

    [LoggerMessage(Level = LogLevel.Information, Message = "Report e-mail subscriptions saved: {Added} added, {Removed} removed")]
    private partial void LogSaved(int added, int removed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Report e-mail subscription denied for site {TargetSiteId}: no report for the user")]
    private partial void LogForbidden(Guid targetSiteId);
}
