using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Policies;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Admin.Policies;

/// <summary>
/// Administration of booking policies (T12, ADR-031): the global default (Global Admins only) and full per-site
/// overrides (Global Admins, or Site Admins of that site – checked against the site read from the database). Removing an
/// override deletes the row (audited) and the site falls back to the global default. All changes are tracked EF changes,
/// so the audit interceptor records them.
/// </summary>
public interface IPolicyAdminService
{
    /// <summary>The global default plus every site in scope (active and inactive) with its effective policy.</summary>
    Task<PolicyOverview> GetOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>Global Admin only.</summary>
    Task<AdminResult<GlobalPolicyDetails>> GetGlobalPolicyAsync(CancellationToken cancellationToken = default);

    /// <summary>Global Admin only. Creates the global row on a fresh installation (<paramref name="rowVersion"/> empty).</summary>
    Task<AdminResult> SaveGlobalPolicyAsync(PolicyInput input, string? rowVersion, CancellationToken cancellationToken = default);

    Task<AdminResult<SitePolicyDetails>> GetSitePolicyAsync(Guid siteId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates (<paramref name="rowVersion"/> empty) or updates the site's own policy. A stale or missing row version, or
    /// an override created/removed by someone else meanwhile, is a <see cref="AdminOutcome.Conflict"/>.
    /// </summary>
    Task<AdminResult> SaveSitePolicyAsync(Guid siteId, PolicyInput input, string? rowVersion, CancellationToken cancellationToken = default);

    /// <summary>Removes the site's own policy so the global default applies again. Idempotent when there is none.</summary>
    Task<AdminResult> RemoveSitePolicyAsync(Guid siteId, string? rowVersion, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IPolicyAdminService"/>
public sealed partial class PolicyAdminService(
    IAppDbContext db,
    IAccessScope scope,
    IClock clock,
    ILogger<PolicyAdminService> logger) : IPolicyAdminService
{
    private const string Module = "Admin";

    public async Task<PolicyOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var sites = await db.Sites.AsNoTracking()
            .WhereAdministrable(scope, s => s.Id)
            .OrderBy(s => s.Name)
            .Select(s => new { s.Id, s.Name, s.Code, s.IsActive })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var siteIds = sites.Select(s => s.Id).ToList();
        var policies = await db.BookingPolicies.AsNoTracking()
            .Where(p => p.SiteId == null || siteIds.Contains(p.SiteId.Value))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var global = policies.FirstOrDefault(p => p.SiteId == null);
        var overrides = policies.Where(p => p.SiteId is not null).ToDictionary(p => p.SiteId!.Value);
        var items = sites
            .Select(s =>
            {
                var effective = EffectivePolicy.Choose(overrides.GetValueOrDefault(s.Id), global);
                return new SitePolicyListItem(s.Id, s.Name, s.Code, s.IsActive, effective.Source, effective.Policy.Settings);
            })
            .ToList();

        return new PolicyOverview(global?.Settings ?? BookingPolicySettings.Default, global is not null, items);
    }

    public async Task<AdminResult<GlobalPolicyDetails>> GetGlobalPolicyAsync(CancellationToken cancellationToken = default)
    {
        if (!scope.IsGlobalAdmin)
        {
            LogForbidden("ViewGlobalPolicy", null);
            return AdminResult<GlobalPolicyDetails>.From(AdminResult.Forbidden());
        }

        var global = await db.BookingPolicies.FirstOrDefaultAsync(p => p.SiteId == null, cancellationToken).ConfigureAwait(false);
        var sitesUsingGlobal = await db.Sites
            .CountAsync(s => !db.BookingPolicies.Any(p => p.SiteId == s.Id), cancellationToken)
            .ConfigureAwait(false);

        return AdminResult<GlobalPolicyDetails>.Ok(global is null
            ? new GlobalPolicyDetails(BookingPolicySettings.Default, IsSaved: false, string.Empty, sitesUsingGlobal)
            : new GlobalPolicyDetails(global.Settings, IsSaved: true, RowVersions.Get(db.BookingPolicies.Entry(global)), sitesUsingGlobal));
    }

    public async Task<AdminResult> SaveGlobalPolicyAsync(PolicyInput input, string? rowVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        const string action = "SaveGlobalPolicy";
        using var _ = logger.BeginOperation(Module, action);

        if (!scope.IsGlobalAdmin)
        {
            LogForbidden(action, null);
            return AdminResult.Forbidden();
        }

        var global = await db.BookingPolicies.FirstOrDefaultAsync(p => p.SiteId == null, cancellationToken).ConfigureAwait(false);
        var settings = ToSettings(input, global?.Settings ?? BookingPolicySettings.Default, out var invalid);
        if (settings is null)
        {
            return invalid!;
        }

        var prepared = PrepareSave(global, rowVersion, settings, () => BookingPolicy.CreateGlobalDefault(settings), action, null);
        if (prepared is not null)
        {
            return prepared;
        }

        var saved = await SaveAsync(action, null, cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogGlobalSaved(global is null);
        }

        return saved;
    }

    public async Task<AdminResult<SitePolicyDetails>> GetSitePolicyAsync(Guid siteId, CancellationToken cancellationToken = default)
    {
        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        var access = CheckSite(site, "ViewSitePolicy");
        if (!access.Succeeded)
        {
            return AdminResult<SitePolicyDetails>.From(access);
        }

        var policies = await db.BookingPolicies
            .Where(p => p.SiteId == siteId || p.SiteId == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var siteOverride = policies.FirstOrDefault(p => p.SiteId == siteId);
        var global = policies.FirstOrDefault(p => p.SiteId == null);
        var effective = EffectivePolicy.Choose(siteOverride, global);

        return AdminResult<SitePolicyDetails>.Ok(new SitePolicyDetails(
            site!.Id, site.Name, site.Code, site.TimeZoneId, site.IsActive,
            effective.Source,
            effective.Policy.Settings,
            global?.Settings ?? BookingPolicySettings.Default,
            siteOverride is null ? string.Empty : RowVersions.Get(db.BookingPolicies.Entry(siteOverride)),
            BuildPreview(effective.Policy, site)));
    }

    public async Task<AdminResult> SaveSitePolicyAsync(Guid siteId, PolicyInput input, string? rowVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        const string action = "SaveSitePolicy";
        using var _ = logger.BeginOperation(Module, action, siteId);

        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        var access = CheckSite(site, action);
        if (!access.Succeeded)
        {
            return access;
        }

        var policies = await db.BookingPolicies
            .Where(p => p.SiteId == siteId || p.SiteId == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var siteOverride = policies.FirstOrDefault(p => p.SiteId == siteId);

        // Settings not on the form (future check-in) are carried over from the policy the site uses today.
        var current = EffectivePolicy.Choose(siteOverride, policies.FirstOrDefault(p => p.SiteId == null)).Policy.Settings;
        var settings = ToSettings(input, current, out var invalid);
        if (settings is null)
        {
            return invalid!;
        }

        var prepared = PrepareSave(siteOverride, rowVersion, settings, () => BookingPolicy.CreateForSite(siteId, settings), action, siteId);
        if (prepared is not null)
        {
            return prepared;
        }

        var saved = await SaveAsync(action, siteId, cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogSitePolicySaved(siteId, siteOverride is null);
        }

        return saved;
    }

    public async Task<AdminResult> RemoveSitePolicyAsync(Guid siteId, string? rowVersion, CancellationToken cancellationToken = default)
    {
        const string action = "RemoveSitePolicy";
        using var _ = logger.BeginOperation(Module, action, siteId);

        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        var access = CheckSite(site, action);
        if (!access.Succeeded)
        {
            return access;
        }

        var siteOverride = await db.BookingPolicies.FirstOrDefaultAsync(p => p.SiteId == siteId, cancellationToken).ConfigureAwait(false);
        if (siteOverride is null)
        {
            return AdminResult.Ok();
        }

        if (!RowVersions.TrySetOriginal(db.BookingPolicies.Entry(siteOverride), rowVersion))
        {
            return Conflict(action, siteId);
        }

        db.BookingPolicies.Remove(siteOverride);
        var saved = await SaveAsync(action, siteId, cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogSitePolicyRemoved(siteId);
        }

        return saved;
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private AdminResult CheckSite(Site? site, string action)
    {
        if (site is null)
        {
            return AdminResult.NotFound();
        }

        if (!scope.CanAdministerSite(site.Id))
        {
            LogForbidden(action, site.Id);
            return AdminResult.Forbidden();
        }

        return AdminResult.Ok();
    }

    /// <summary>
    /// Updates <paramref name="existing"/> (row version checked) or adds a new policy. A form rendered for an existing
    /// row whose row is gone now, or a form for a new row while one exists now, is a conflict. Returns <c>null</c> when
    /// ready to save.
    /// </summary>
    private AdminResult? PrepareSave(
        BookingPolicy? existing, string? rowVersion, BookingPolicySettings settings, Func<BookingPolicy> create, string action, Guid? siteId)
    {
        if (existing is null)
        {
            if (!string.IsNullOrEmpty(rowVersion))
            {
                return Conflict(action, siteId);
            }

            db.BookingPolicies.Add(create());
            return null;
        }

        if (!RowVersions.TrySetOriginal(db.BookingPolicies.Entry(existing), rowVersion))
        {
            return Conflict(action, siteId);
        }

        existing.Update(settings);
        return null;
    }

    /// <summary>Form values → validated settings; <c>null</c> plus <paramref name="invalid"/> when the input is rejected.</summary>
    private BookingPolicySettings? ToSettings(PolicyInput input, BookingPolicySettings current, out AdminResult? invalid)
    {
        invalid = null;
        string? missing = input switch
        {
            { WorkdayStart: null } => nameof(PolicyInput.WorkdayStart),
            { WorkdayEnd: null } => nameof(PolicyInput.WorkdayEnd),
            { HalfDaySplit: null } => nameof(PolicyInput.HalfDaySplit),
            { MaxDaysAhead: null } => nameof(PolicyInput.MaxDaysAhead),
            _ => null,
        };
        if (missing is not null)
        {
            invalid = Invalid(missing, "This value is required.");
            return null;
        }

        foreach (var (field, minutes) in new[]
                 {
                     (nameof(PolicyInput.MaxDurationMinutes), input.MaxDurationMinutes),
                     (nameof(PolicyInput.CancellationCutoffMinutes), input.CancellationCutoffMinutes),
                 })
        {
            if (minutes is < 0 or > PolicyInput.MaxMinutes)
            {
                invalid = Invalid(field, $"Enter a number of minutes between 0 and {PolicyInput.MaxMinutes}.");
                return null;
            }
        }

        var modes = (input.AllowFullDay ? BookingModes.FullDay : BookingModes.None)
                    | (input.AllowHalfDay ? BookingModes.HalfDay : BookingModes.None)
                    | (input.AllowCustom ? BookingModes.Custom : BookingModes.None);

        var settings = current with
        {
            AllowedModes = modes,
            WorkdayStart = TruncateToMinute(input.WorkdayStart!.Value),
            WorkdayEnd = TruncateToMinute(input.WorkdayEnd!.Value),
            HalfDaySplit = TruncateToMinute(input.HalfDaySplit!.Value),
            MaxDaysAhead = input.MaxDaysAhead!.Value,
            MaxDuration = input.MaxDurationMinutes is { } duration ? TimeSpan.FromMinutes(duration) : null,
            MaxActiveBookingsPerUser = input.MaxActiveBookings,
            AllowWeekends = input.AllowWeekends,
            CancellationCutoff = input.CancellationCutoffMinutes is { } cutoff ? TimeSpan.FromMinutes(cutoff) : null,
        };

        try
        {
            settings.Validate();
            return settings;
        }
        catch (DomainValidationException ex)
        {
            invalid = Invalid(FieldFor(ex.Code), ex.Message);
            return null;
        }
    }

    private static TimeOnly TruncateToMinute(TimeOnly time) => new(time.Hour, time.Minute);

    /// <summary>Domain code <c>BookingPolicy.{Property}.Invalid</c> → input field name.</summary>
    private static string FieldFor(string code)
    {
        var parts = code.Split('.');
        var property = parts.Length >= 2 ? parts[1] : string.Empty;
        return property switch
        {
            nameof(BookingPolicySettings.AllowedModes) => nameof(PolicyInput.AllowFullDay),
            nameof(BookingPolicySettings.MaxDuration) => nameof(PolicyInput.MaxDurationMinutes),
            nameof(BookingPolicySettings.MaxActiveBookingsPerUser) => nameof(PolicyInput.MaxActiveBookings),
            nameof(BookingPolicySettings.CancellationCutoff) => nameof(PolicyInput.CancellationCutoffMinutes),
            nameof(BookingPolicySettings.WorkdayEnd) or nameof(BookingPolicySettings.HalfDaySplit)
                or nameof(BookingPolicySettings.MaxDaysAhead) => property,
            _ => string.Empty,
        };
    }

    private PolicyPreview? BuildPreview(BookingPolicy policy, Site site)
    {
        try
        {
            return PolicyPreview.Build(policy, site.GetTimeZone(), clock.UtcNow);
        }
        catch (TimeZoneNotFoundException)
        {
            // The site's zone is missing from this server's time zone database – the page shows no preview.
            return null;
        }
    }

    private async Task<AdminResult> SaveAsync(string action, Guid? siteId, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AdminResult.Ok();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(action, siteId);
        }
        catch (UniqueConstraintViolationException)
        {
            // Someone else created the same policy (global or this site's) between load and save.
            return Conflict(action, siteId);
        }
    }

    private AdminResult Invalid(string field, string message)
    {
        LogInvalid(field);
        return AdminResult.Invalid(field, message);
    }

    private AdminResult Conflict(string action, Guid? siteId)
    {
        LogConflict(action, siteId);
        return AdminResult.Conflict();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Global default booking policy saved (created: {Created})")]
    private partial void LogGlobalSaved(bool created);

    [LoggerMessage(Level = LogLevel.Information, Message = "Booking policy of site {PolicySiteId} saved (created: {Created})")]
    private partial void LogSitePolicySaved(Guid policySiteId, bool created);

    [LoggerMessage(Level = LogLevel.Information, Message = "Booking policy of site {PolicySiteId} removed – the global default applies")]
    private partial void LogSitePolicyRemoved(Guid policySiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid? targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Booking policy input rejected: {Field}")]
    private partial void LogInvalid(string field);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} for site {TargetSiteId} rejected: changed by someone else")]
    private partial void LogConflict(string adminAction, Guid? targetSiteId);
}
