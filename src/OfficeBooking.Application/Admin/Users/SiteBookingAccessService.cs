using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Admin.Users;

/// <summary>Who can book on a site (T17k, ADR-046) as shown on the site's booking access page.</summary>
public sealed record SiteBookingAccess(Guid SiteId, string SiteName, bool SiteIsActive, DateOnly Today, IReadOnlyList<SiteAccessGrantItem> Grants)
{
    public IEnumerable<SiteAccessGrantItem> Groups => Grants.Where(g => g.IsGroup);

    public IEnumerable<SiteAccessGrantItem> People => Grants.Where(g => !g.IsGroup);
}

/// <summary>A grant: an AD group, or a user (<see cref="UserId"/>); <see cref="LastDay"/> <c>null</c> = until further notice.</summary>
public sealed record SiteAccessGrantItem(
    Guid Id,
    bool IsGroup,
    string Name,
    string? DomainUsername,
    Guid? UserId,
    bool UserIsActive,
    DateOnly? LastDay,
    bool HasEnded,
    DateTimeOffset CreatedAt,
    string? CreatedBy);

/// <summary>Outcome of a grant change: bookings cancelled, and whether a group could be checked in the directory.</summary>
public sealed record SiteAccessChange(int CancelledBookings, bool VerifiedInDirectory = true, bool DirectoryUnavailable = false);

/// <summary>
/// Site access grants for booking (T17k, ADR-046): AD groups (the normal case) and single users, each until further
/// notice or through a last day (site-local). Managed by the site's Site Admins and Global Admins (site read from the
/// database); every change is audited and refreshes the cached access of the affected users. When a grant is removed or
/// gets a last day the admin chooses whether future bookings that are no longer covered – by any grant or role of the
/// user – are kept or cancelled.
/// </summary>
public interface ISiteBookingAccessService
{
    Task<AdminResult<SiteBookingAccess>> GetAsync(Guid siteId, CancellationToken cancellationToken = default);

    /// <summary>Grants a user (by <c>DOMAIN\name</c>, must have signed in once) access to the site.</summary>
    Task<AdminResult<SiteAccessChange>> AddUserAsync(Guid siteId, string? domainUsername, DateOnly? lastDay, CancellationToken cancellationToken = default);

    /// <summary>Grants the members of an AD group access to the site.</summary>
    Task<AdminResult<SiteAccessChange>> AddGroupAsync(Guid siteId, string? groupName, DateOnly? lastDay, CancellationToken cancellationToken = default);

    /// <summary>Changes a grant's last day (<c>null</c> = until further notice); optionally cancels bookings after it.</summary>
    Task<AdminResult<SiteAccessChange>> SetLastDayAsync(Guid grantId, DateOnly? lastDay, bool cancelBookings, CancellationToken cancellationToken = default);

    /// <summary>Removes a grant; optionally cancels the future bookings it no longer covers.</summary>
    Task<AdminResult<SiteAccessChange>> RemoveAsync(Guid grantId, bool cancelBookings, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISiteBookingAccessService"/>
public sealed partial class SiteBookingAccessService(
    IAppDbContext db,
    IAccessScope scope,
    ICurrentActor actor,
    IDirectoryService directory,
    IUserAccessResolver accessResolver,
    IUserAccessCache accessCache,
    IClock clock,
    ILogger<SiteBookingAccessService> logger) : ISiteBookingAccessService
{
    private const string Module = "Admin";

    /// <summary>Last days further ahead than this are refused (typing errors such as 2206).</summary>
    public const int MaxYearsAhead = 10;

    public async Task<AdminResult<SiteBookingAccess>> GetAsync(Guid siteId, CancellationToken cancellationToken = default)
    {
        var site = await SiteAsync(siteId, cancellationToken).ConfigureAwait(false);
        if (site is null)
        {
            return AdminResult<SiteBookingAccess>.From(AdminResult.NotFound());
        }

        if (!scope.CanAdministerSite(site.Id))
        {
            LogForbidden("ViewBookingAccess", site.Id);
            return AdminResult<SiteBookingAccess>.From(AdminResult.Forbidden());
        }

        var today = SiteReach.Today(site.TimeZoneId, clock.UtcNow);
        var rows = await (
                from g in db.SiteAccessGrants.AsNoTracking()
                where g.SiteId == siteId
                join u in db.Users.AsNoTracking() on g.UserId equals u.Id into users
                from u in users.DefaultIfEmpty()
                select new
                {
                    g.Id, g.GroupName, g.UserId, g.LastDay, g.CreatedAt, g.CreatedBy,
                    DisplayName = u == null ? null : u.DisplayName,
                    DomainUsername = u == null ? null : u.DomainUsername,
                    UserIsActive = u != null && u.IsActive,
                })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var grants = rows
            .Select(r => new SiteAccessGrantItem(
                r.Id,
                r.GroupName is not null,
                r.GroupName ?? r.DisplayName ?? r.DomainUsername ?? "(unknown user)",
                r.DomainUsername,
                r.UserId,
                r.GroupName is not null || r.UserIsActive,
                r.LastDay,
                r.LastDay is { } last && last < today,
                r.CreatedAt,
                r.CreatedBy))
            .OrderBy(g => g.IsGroup ? 0 : 1)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return AdminResult<SiteBookingAccess>.Ok(new SiteBookingAccess(site.Id, site.Name, site.IsActive, today, grants));
    }

    public async Task<AdminResult<SiteAccessChange>> AddUserAsync(Guid siteId, string? domainUsername, DateOnly? lastDay, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "AddBookingAccessUser", siteId);
        if (string.IsNullOrWhiteSpace(domainUsername))
        {
            return Invalid("Username", "Enter the user's sign-in name (DOMAIN\\name).");
        }

        // Authorize before revealing whether the user exists.
        var (site, failure) = await CheckSiteAsync(siteId, "AddBookingAccessUser", cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        if (CheckLastDay(lastDay, site!) is { } badDay)
        {
            return badDay;
        }

        var normalized = User.NormalizeUsername(domainUsername);
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.NormalizedDomainUsername == normalized, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return Invalid("Username", "No user with this sign-in name has used the app yet. They must sign in once, or use an AD group instead.");
        }

        if (await db.SiteAccessGrants.AnyAsync(g => g.SiteId == siteId && g.UserId == user.Id, cancellationToken).ConfigureAwait(false))
        {
            return Invalid("Username", "This person already has access to the site. Change the last day in the list instead.");
        }

        var grant = SiteAccessGrant.ForUser(siteId, user.Id, lastDay);
        db.SiteAccessGrants.Add(grant);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<SiteAccessChange>.From(saved);
        }

        accessCache.InvalidateUser(user.ObjectSid);
        LogGrantChanged("AddBookingAccessUser", grant.Id, siteId, user.DomainUsername, lastDay);
        return AdminResult<SiteAccessChange>.Ok(new SiteAccessChange(0));
    }

    public async Task<AdminResult<SiteAccessChange>> AddGroupAsync(Guid siteId, string? groupName, DateOnly? lastDay, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "AddBookingAccessGroup", siteId);
        var (site, failure) = await CheckSiteAsync(siteId, "AddBookingAccessGroup", cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        if (CheckLastDay(lastDay, site!) is { } badDay)
        {
            return badDay;
        }

        SiteAccessGrant grant;
        try
        {
            grant = SiteAccessGrant.ForGroup(siteId, groupName!, lastDay);
        }
        catch (DomainValidationException ex)
        {
            return Invalid("GroupName", ex.Message, ex.Code);
        }

        if (await db.SiteAccessGrants.AnyAsync(g => g.SiteId == siteId && g.NormalizedGroupName == grant.NormalizedGroupName, cancellationToken).ConfigureAwait(false))
        {
            return Invalid("GroupName", "This group already has access to the site.");
        }

        var exists = await directory.GroupExistsAsync(grant.GroupName!, cancellationToken).ConfigureAwait(false);
        if (exists == false)
        {
            return Invalid("GroupName", "No security group with this name was found in Active Directory.", "GroupName.NotInDirectory");
        }

        db.SiteAccessGrants.Add(grant);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<SiteAccessChange>.From(saved);
        }

        accessCache.InvalidateAll();
        LogGrantChanged("AddBookingAccessGroup", grant.Id, siteId, grant.GroupName!, lastDay);
        return AdminResult<SiteAccessChange>.Ok(new SiteAccessChange(0, VerifiedInDirectory: exists == true));
    }

    public async Task<AdminResult<SiteAccessChange>> SetLastDayAsync(Guid grantId, DateOnly? lastDay, bool cancelBookings, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "SetBookingAccessLastDay");
        var (grant, site, failure) = await LoadGrantAsync(grantId, "SetBookingAccessLastDay", cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        if (CheckLastDay(lastDay, site!) is { } badDay)
        {
            return badDay;
        }

        grant!.SetLastDay(lastDay);
        return await ApplyAsync(grant, site!, removed: false, cancelBookings && lastDay is not null, "SetBookingAccessLastDay", cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult<SiteAccessChange>> RemoveAsync(Guid grantId, bool cancelBookings, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "RemoveBookingAccess");
        var (grant, site, failure) = await LoadGrantAsync(grantId, "RemoveBookingAccess", cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        db.SiteAccessGrants.Remove(grant!);
        return await ApplyAsync(grant!, site!, removed: true, cancelBookings, "RemoveBookingAccess", cancellationToken).ConfigureAwait(false);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Saves the grant change, refreshes cached access, then – when asked – cancels the affected future bookings that no
    /// grant or role of their owner covers any more. For a group the directory must answer first (otherwise members who
    /// still have access through another group could not be told apart): when it does not, bookings are kept.
    /// </summary>
    private async Task<AdminResult<SiteAccessChange>> ApplyAsync(
        SiteAccessGrant grant, SiteRow site, bool removed, bool cancelBookings, string action, CancellationToken cancellationToken)
    {
        var directoryDown = false;
        if (cancelBookings && grant.IsGroupGrant)
        {
            directoryDown = await directory.GroupExistsAsync(grant.GroupName!, cancellationToken).ConfigureAwait(false) is null;
        }

        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<SiteAccessChange>.From(saved);
        }

        var affectedSid = grant.UserId is { } userId
            ? await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.ObjectSid).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
        if (affectedSid is not null)
        {
            accessCache.InvalidateUser(affectedSid);
        }
        else
        {
            accessCache.InvalidateAll();
        }

        LogGrantChanged(action, grant.Id, site.Id, grant.GroupName ?? grant.UserId?.ToString() ?? string.Empty, removed ? null : grant.LastDay);

        var cancelled = 0;
        if (cancelBookings && !directoryDown)
        {
            // Bookings starting after the last day (or from now on when removed) are the ones the change can affect.
            var zone = TimeZoneInfo.FindSystemTimeZoneById(site.TimeZoneId);
            var from = removed || grant.LastDay is not { } last
                ? clock.UtcNow
                : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(last.AddDays(1).ToDateTime(TimeOnly.MinValue), zone), TimeSpan.Zero);
            cancelled = await CancelUncoveredAsync(site, grant.UserId, from, zone, cancellationToken).ConfigureAwait(false);
        }
        else if (cancelBookings)
        {
            LogDirectoryUnavailable(grant.GroupName!);
        }

        return AdminResult<SiteAccessChange>.Ok(new SiteAccessChange(cancelled, DirectoryUnavailable: directoryDown));
    }

    /// <summary>
    /// Cancels active bookings on the site that start at or after <paramref name="from"/> (and in the future) whose owner
    /// – <paramref name="onlyUserId"/> for a user grant, anyone for a group grant – no longer reaches the site on the
    /// booking's day. Each owner's access is resolved again (grants, groups, roles) after the change was saved.
    /// </summary>
    private async Task<int> CancelUncoveredAsync(SiteRow site, Guid? onlyUserId, DateTimeOffset from, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var start = from > now ? from : now;
        var bookings = await (
                from b in db.Bookings
                join d in db.Desks on b.DeskId equals d.Id
                where d.SiteId == site.Id && b.Status == BookingStatus.Active && b.StartUtc >= start
                      && b.GuestName == null // guest bookings are made by managers, not bound to the host's access (ADR-048)
                      && (onlyUserId == null || b.UserId == onlyUserId)
                select b)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (bookings.Count == 0)
        {
            return 0;
        }

        var ownerIds = bookings.Select(b => b.UserId).Distinct().ToList();
        var owners = await db.Users.AsNoTracking()
            .Where(u => ownerIds.Contains(u.Id))
            .Select(u => new ProvisionedUser(u.Id, u.ObjectSid, u.DomainUsername, u.DisplayName, u.IsActive))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var actorId = actor.UserId ?? Guid.Empty;
        var cancelled = 0;
        foreach (var owner in owners)
        {
            var access = await accessResolver.ResolveAsync(owner, cancellationToken).ConfigureAwait(false);
            foreach (var booking in bookings.Where(b => b.UserId == owner.Id))
            {
                if (Covers(access, site.Id, SiteReach.DayOf(booking.StartUtc, zone)))
                {
                    continue;
                }

                booking.Cancel(actorId, now);
                db.OutboxMessages.Add(BookingEvents.Create(BookingEvents.Cancelled, booking, site.Id, actorId, now));
                cancelled++;
            }
        }

        if (cancelled > 0)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            LogBookingsCancelled(cancelled, site.Id);
        }

        return cancelled;
    }

    private static bool Covers(UserAccess access, Guid siteId, DateOnly day) =>
        access.IsGlobalAdmin
        || access.AdminSiteIds.Contains(siteId)
        || access.ManagedSiteIds.Contains(siteId)
        || access.PowerUserSiteIds.Contains(siteId)
        || access.TeamMemberIds.ContainsKey(siteId)
        || (access.BookingSites.TryGetValue(siteId, out var last) && (last is null || day <= last.Value));

    private async Task<(SiteAccessGrant? Grant, SiteRow? Site, AdminResult<SiteAccessChange>? Failure)> LoadGrantAsync(
        Guid grantId, string action, CancellationToken cancellationToken)
    {
        var grant = await db.SiteAccessGrants.FirstOrDefaultAsync(g => g.Id == grantId, cancellationToken).ConfigureAwait(false);
        if (grant is null)
        {
            return (null, null, AdminResult<SiteAccessChange>.From(AdminResult.NotFound()));
        }

        var (site, failure) = await CheckSiteAsync(grant.SiteId, action, cancellationToken).ConfigureAwait(false);
        return (grant, site, failure);
    }

    /// <summary>The site exists and the user is its Site Admin (or Global Admin).</summary>
    private async Task<(SiteRow? Site, AdminResult<SiteAccessChange>? Failure)> CheckSiteAsync(Guid siteId, string action, CancellationToken cancellationToken)
    {
        var site = await SiteAsync(siteId, cancellationToken).ConfigureAwait(false);
        if (site is null)
        {
            return (null, AdminResult<SiteAccessChange>.From(AdminResult.NotFound()));
        }

        if (!scope.CanAdministerSite(siteId))
        {
            LogForbidden(action, siteId);
            return (null, AdminResult<SiteAccessChange>.From(AdminResult.Forbidden()));
        }

        return (site, null);
    }

    /// <summary>A last day must be today or later (site-local) and not absurdly far ahead.</summary>
    private AdminResult<SiteAccessChange>? CheckLastDay(DateOnly? lastDay, SiteRow site)
    {
        if (lastDay is not { } day)
        {
            return null;
        }

        var today = SiteReach.Today(site.TimeZoneId, clock.UtcNow);
        if (day < today)
        {
            return Invalid("LastDay", "The last day cannot be in the past. Remove the access instead.");
        }

        return day > today.AddYears(MaxYearsAhead)
            ? Invalid("LastDay", $"The last day can be at most {MaxYearsAhead} years ahead. Leave it empty for until further notice.")
            : null;
    }

    private Task<SiteRow?> SiteAsync(Guid siteId, CancellationToken cancellationToken) =>
        db.Sites.AsNoTracking()
            .Where(s => s.Id == siteId)
            .Select(s => new SiteRow(s.Id, s.Name, s.TimeZoneId, s.IsActive))
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<AdminResult> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AdminResult.Ok();
        }
        catch (DbUpdateConcurrencyException)
        {
            return AdminResult.Conflict();
        }
        catch (UniqueConstraintViolationException)
        {
            LogInvalid("BookingAccess.Duplicate");
            return AdminResult.Invalid(string.Empty, "This access was just added by someone else. Reload the page.");
        }
    }

    private AdminResult<SiteAccessChange> Invalid(string field, string message, string? code = null)
    {
        LogInvalid(code ?? field);
        return AdminResult<SiteAccessChange>.From(AdminResult.Invalid(field, message));
    }

    private sealed record SiteRow(Guid Id, string Name, string TimeZoneId, bool IsActive);

    [LoggerMessage(Level = LogLevel.Information, Message = "{AdminAction}: grant {GrantId} on site {TargetSiteId} for {Grantee}, last day {LastDay}")]
    private partial void LogGrantChanged(string adminAction, Guid grantId, Guid targetSiteId, string grantee, DateOnly? lastDay);

    [LoggerMessage(Level = LogLevel.Information, Message = "{CancelledCount} future bookings on site {TargetSiteId} cancelled: their owners no longer have access")]
    private partial void LogBookingsCancelled(int cancelledCount, Guid targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bookings kept after a change of the access of group {GroupName}: the directory could not be reached to tell who still has access")]
    private partial void LogDirectoryUnavailable(string groupName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin input rejected: {ValidationCode}")]
    private partial void LogInvalid(string validationCode);
}
