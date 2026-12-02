using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Holidays;

namespace OfficeBooking.Application.Holidays;

/// <summary>
/// A site's holidays (T33, ADR-063): which calendar the site follows, single holidays switched off for the site, and the
/// site's own closure days. Site Admins of the site and Global Admins (<c>CanAdministerSite</c>, site read from the
/// database). Every change is audited.
/// </summary>
public interface ISiteHolidayAdminService
{
    /// <summary>The site's settings with the holidays and closure days of <paramref name="year"/> (default: current year).</summary>
    Task<AdminResult<SiteHolidaySettings>> GetAsync(Guid siteId, int? year = null, CancellationToken cancellationToken = default);

    /// <summary>Links the site to a calendar (<c>null</c> = none).</summary>
    Task<AdminResult> SetCalendarAsync(Guid siteId, Guid? calendarId, CancellationToken cancellationToken = default);

    /// <summary>Switches a holiday of the site's calendar off (<paramref name="off"/>) or on again for the site.</summary>
    Task<AdminResult> SetHolidayOffAsync(Guid siteId, DateOnly date, bool off, CancellationToken cancellationToken = default);

    Task<AdminResult> AddClosureDayAsync(Guid siteId, DateOnly? date, string? name, CancellationToken cancellationToken = default);

    Task<AdminResult> DeleteClosureDayAsync(Guid closureDayId, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISiteHolidayAdminService"/>
public sealed partial class SiteHolidayAdminService(
    IAppDbContext db,
    IAccessScope scope,
    IClock clock,
    ILogger<SiteHolidayAdminService> logger) : ISiteHolidayAdminService
{
    private const string Module = "Admin";
    private const string ClosureTaken = "The site already has a closure day on this date.";

    public async Task<AdminResult<SiteHolidaySettings>> GetAsync(Guid siteId, int? year = null, CancellationToken cancellationToken = default)
    {
        var site = await db.Sites.AsNoTracking()
            .Where(s => s.Id == siteId)
            .Select(s => new { s.Id, s.Name, s.TimeZoneId, s.HolidayCalendarId })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (Check(site?.Id, "ViewSiteHolidays") is { } denied)
        {
            return AdminResult<SiteHolidaySettings>.From(denied);
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(site!.TimeZoneId);
        var current = TimeZoneInfo.ConvertTime(clock.UtcNow, zone).Year;
        var shown = year is { } wanted and >= HolidayRules.MinYear and <= HolidayRules.MaxYear ? wanted : current;
        var first = new DateOnly(shown, 1, 1);
        var last = new DateOnly(shown, 12, 31);

        var calendars = await db.HolidayCalendars.AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new HolidayCalendarOption(c.Id, c.Name))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var calendarId = site.HolidayCalendarId;

        var holidays = calendarId is { } id
            ? await db.Holidays.AsNoTracking()
                .Where(h => h.CalendarId == id && h.Date >= first && h.Date <= last)
                .OrderBy(h => h.Date)
                .Select(h => new { h.Date, h.Name })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false)
            : [];
        var off = (await db.SiteHolidayOptOuts.AsNoTracking()
                .Where(o => o.SiteId == siteId && o.Date >= first && o.Date <= last)
                .Select(o => o.Date)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .ToHashSet();
        var closures = await db.SiteClosureDays.AsNoTracking()
            .Where(c => c.SiteId == siteId && c.Date >= first && c.Date <= last)
            .OrderBy(c => c.Date)
            .Select(c => new SiteClosureItem(c.Id, c.Date, c.Name))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Years worth offering: the calendar's years, the closure days' years, and the current and next year.
        var calendarYears = calendarId is { } cid
            ? await db.Holidays.AsNoTracking().Where(h => h.CalendarId == cid).Select(h => h.Date.Year).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false)
            : [];
        var closureYears = await db.SiteClosureDays.AsNoTracking().Where(c => c.SiteId == siteId).Select(c => c.Date.Year).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        int[] years = [.. calendarYears.Concat(closureYears).Append(current).Append(current + 1).Append(shown).Distinct().Order()];

        return AdminResult<SiteHolidaySettings>.Ok(new SiteHolidaySettings(
            site.Id,
            site.Name,
            calendarId,
            calendars.FirstOrDefault(c => c.Id == calendarId)?.Name,
            calendars,
            shown,
            years,
            [.. holidays.Select(h => new SiteHolidayItem(h.Date, h.Name, off.Contains(h.Date)))],
            closures));
    }

    public async Task<AdminResult> SetCalendarAsync(Guid siteId, Guid? calendarId, CancellationToken cancellationToken = default)
    {
        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "SetSiteHolidayCalendar", site?.Id);
        if (Check(site?.Id, "SetSiteHolidayCalendar") is { } denied)
        {
            return denied;
        }

        if (calendarId is { } id && !await db.HolidayCalendars.AnyAsync(c => c.Id == id, cancellationToken).ConfigureAwait(false))
        {
            LogInvalid("Calendar.Unknown");
            return AdminResult.Invalid("CalendarId", "The holiday calendar does not exist (any more). Reload and pick again.");
        }

        if (site!.HolidayCalendarId == calendarId)
        {
            return AdminResult.Ok();
        }

        site.SetHolidayCalendar(calendarId);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogCalendarLinked(siteId, calendarId);
        }

        return saved;
    }

    public async Task<AdminResult> SetHolidayOffAsync(Guid siteId, DateOnly date, bool off, CancellationToken cancellationToken = default)
    {
        var site = await db.Sites.AsNoTracking()
            .Where(s => s.Id == siteId)
            .Select(s => new { s.Id, s.HolidayCalendarId })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var action = off ? "SwitchOffSiteHoliday" : "SwitchOnSiteHoliday";
        using var _ = logger.BeginOperation(Module, action, site?.Id);
        if (Check(site?.Id, action) is { } denied)
        {
            return denied;
        }

        var existing = await db.SiteHolidayOptOuts.FirstOrDefaultAsync(o => o.SiteId == siteId && o.Date == date, cancellationToken).ConfigureAwait(false);
        if (!off)
        {
            if (existing is null)
            {
                return AdminResult.Ok();
            }

            db.SiteHolidayOptOuts.Remove(existing);
        }
        else
        {
            if (existing is not null)
            {
                return AdminResult.Ok();
            }

            var isHoliday = site!.HolidayCalendarId is { } calendarId
                            && await db.Holidays.AnyAsync(h => h.CalendarId == calendarId && h.Date == date, cancellationToken).ConfigureAwait(false);
            if (!isHoliday)
            {
                LogInvalid("Holiday.NotInCalendar");
                return AdminResult.Invalid(string.Empty, "This day is not a holiday of the site's calendar.");
            }

            db.SiteHolidayOptOuts.Add(SiteHolidayOptOut.Create(siteId, date));
        }

        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogHolidaySwitched(siteId, date, off ? "off" : "on");
        }

        // A double click that inserted twice: the unique index keeps one row, which is what was asked for.
        return saved.Outcome == AdminOutcome.Invalid && off ? AdminResult.Ok() : saved;
    }

    public async Task<AdminResult> AddClosureDayAsync(Guid siteId, DateOnly? date, string? name, CancellationToken cancellationToken = default)
    {
        var exists = await db.Sites.AnyAsync(s => s.Id == siteId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "AddSiteClosureDay", exists ? siteId : null);
        if (Check(exists ? siteId : null, "AddSiteClosureDay") is { } denied)
        {
            return denied;
        }

        if (date is not { } day)
        {
            LogInvalid("Date.Required");
            return AdminResult.Invalid("Date", "Pick a date.");
        }

        SiteClosureDay closure;
        try
        {
            closure = SiteClosureDay.Create(siteId, day, name!);
        }
        catch (DomainValidationException ex)
        {
            var dot = ex.Code.IndexOf('.', StringComparison.Ordinal);
            LogInvalid(ex.Code);
            return AdminResult.Invalid(dot > 0 ? ex.Code[..dot] : string.Empty, ex.Message);
        }

        if (await db.SiteClosureDays.AnyAsync(c => c.SiteId == siteId && c.Date == day, cancellationToken).ConfigureAwait(false))
        {
            LogInvalid("Date.Duplicate");
            return AdminResult.Invalid("Date", ClosureTaken);
        }

        db.SiteClosureDays.Add(closure);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogClosureChanged(siteId, closure.Id, "added");
        }

        return saved;
    }

    public async Task<AdminResult> DeleteClosureDayAsync(Guid closureDayId, CancellationToken cancellationToken = default)
    {
        var closure = await db.SiteClosureDays.FirstOrDefaultAsync(c => c.Id == closureDayId, cancellationToken).ConfigureAwait(false);
        using var _ = logger.BeginOperation(Module, "DeleteSiteClosureDay", closure?.SiteId);
        if (Check(closure?.SiteId, "DeleteSiteClosureDay") is { } denied)
        {
            return denied;
        }

        db.SiteClosureDays.Remove(closure!);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogClosureChanged(closure!.SiteId, closureDayId, "deleted");
        }

        return saved;
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private AdminResult? Check(Guid? siteId, string action)
    {
        if (siteId is null)
        {
            return AdminResult.NotFound();
        }

        if (scope.CanAdministerSite(siteId.Value))
        {
            return null;
        }

        using var _ = logger.BeginOperation(Module, action, siteId);
        LogForbidden(action, siteId);
        return AdminResult.Forbidden();
    }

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
            LogInvalid("Date.Duplicate");
            return AdminResult.Invalid("Date", ClosureTaken);
        }
        catch (ReferenceConstraintViolationException)
        {
            // The calendar was deleted between the check and the save.
            LogInvalid("Calendar.Unknown");
            return AdminResult.Invalid("CalendarId", "The holiday calendar does not exist (any more). Reload and pick again.");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Site {TargetSiteId} linked to holiday calendar {HolidayCalendarId}")]
    private partial void LogCalendarLinked(Guid targetSiteId, Guid? holidayCalendarId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Site {TargetSiteId}: holiday on {Date} switched {State}")]
    private partial void LogHolidaySwitched(Guid targetSiteId, DateOnly date, string state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Site {TargetSiteId}: closure day {ClosureDayId} {Change}")]
    private partial void LogClosureChanged(Guid targetSiteId, Guid closureDayId, string change);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied for site {TargetSiteId}: outside the user's scope")]
    private partial void LogForbidden(string adminAction, Guid? targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin input rejected: {ValidationCode}")]
    private partial void LogInvalid(string validationCode);
}
