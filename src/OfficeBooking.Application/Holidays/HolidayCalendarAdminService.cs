using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Holidays;

namespace OfficeBooking.Application.Holidays;

/// <summary>
/// Holiday calendars (T33, ADR-063) – Global Admins only: create (optionally from a built-in rule set), rename, delete an
/// unused calendar, generate a year, import iCal/CSV, add and remove single entries, and the reminder e-mail opt-in.
/// Every change is audited. Sites link to a calendar on their own page (<see cref="ISiteHolidayAdminService"/>).
/// </summary>
public interface IHolidayCalendarAdminService
{
    Task<AdminResult<HolidayCalendarOverview>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>A calendar with the entries of <paramref name="year"/> (default: the current year, else the latest one).</summary>
    Task<AdminResult<HolidayCalendarDetails>> GetAsync(Guid calendarId, int? year = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a calendar. With a rule set, the current year and – from October – next year are generated right away.
    /// </summary>
    Task<AdminResult<Guid>> CreateAsync(string? name, string? ruleSet, CancellationToken cancellationToken = default);

    Task<AdminResult> RenameAsync(Guid calendarId, string? name, string? rowVersion, CancellationToken cancellationToken = default);

    /// <summary>Deletes a calendar no site links to, with its entries.</summary>
    Task<AdminResult> DeleteAsync(Guid calendarId, CancellationToken cancellationToken = default);

    /// <summary>Adds the rule set's holidays of <paramref name="year"/> that are missing (existing dates are kept as they are).</summary>
    Task<AdminResult<HolidayAddOutcome>> GenerateYearAsync(Guid calendarId, int year, CancellationToken cancellationToken = default);

    /// <summary>Adds the days of an iCal/CSV file that are missing (<see cref="HolidayImportParser"/>).</summary>
    Task<AdminResult<HolidayAddOutcome>> ImportAsync(Guid calendarId, string content, CancellationToken cancellationToken = default);

    Task<AdminResult> AddEntryAsync(Guid calendarId, DateOnly? date, string? name, CancellationToken cancellationToken = default);

    Task<AdminResult> DeleteEntryAsync(Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>Calendars in use with a missing year (current year; from October also next year). Empty for non-Global Admins.</summary>
    Task<IReadOnlyList<MissingHolidayYear>> GetMissingAsync(CancellationToken cancellationToken = default);

    /// <summary>Switches the reminder e-mail on or off for the signed-in Global Admin.</summary>
    Task<AdminResult> SetReminderAsync(bool subscribed, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IHolidayCalendarAdminService"/>
public sealed partial class HolidayCalendarAdminService(
    IAppDbContext db,
    IAccessScope scope,
    ICurrentActor actor,
    IOptions<ReportMailOptions> mailOptions,
    IClock clock,
    ILogger<HolidayCalendarAdminService> logger) : IHolidayCalendarAdminService
{
    private const string Module = "Admin";
    private const string NameTaken = "Another holiday calendar already has this name.";

    public async Task<AdminResult<HolidayCalendarOverview>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (Check("ViewHolidayCalendars") is { } denied)
        {
            return AdminResult<HolidayCalendarOverview>.From(denied);
        }

        var calendars = await db.HolidayCalendars.AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.RuleSet,
                Entries = db.Holidays.Count(h => h.CalendarId == c.Id),
                Sites = db.Sites.Count(s => s.HolidayCalendarId == c.Id),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var years = (await db.Holidays.AsNoTracking()
                .Select(h => new { h.CalendarId, h.Date.Year })
                .Distinct()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .ToLookup(h => h.CalendarId, h => h.Year);

        var missing = await HolidayCoverage.FindMissingAsync(db, Today, cancellationToken).ConfigureAwait(false);
        var userId = actor.UserId;
        var subscribed = userId is { } id
                         && await db.HolidayReminderSubscriptions.AnyAsync(s => s.UserId == id, cancellationToken).ConfigureAwait(false);
        var email = userId is { } uid
            ? await db.Users.AsNoTracking().Where(u => u.Id == uid).Select(u => u.Email).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;

        return AdminResult<HolidayCalendarOverview>.Ok(new HolidayCalendarOverview(
            [.. calendars.Select(c => new HolidayCalendarListItem(
                c.Id, c.Name, HolidayRules.Find(c.RuleSet)?.Name, [.. years[c.Id].Order()], c.Entries, c.Sites))],
            missing,
            subscribed,
            string.IsNullOrWhiteSpace(email) ? null : email,
            mailOptions.Value.Enabled));
    }

    public async Task<AdminResult<HolidayCalendarDetails>> GetAsync(Guid calendarId, int? year = null, CancellationToken cancellationToken = default)
    {
        if (Check("ViewHolidayCalendars") is { } denied)
        {
            return AdminResult<HolidayCalendarDetails>.From(denied);
        }

        var calendar = await db.HolidayCalendars.FirstOrDefaultAsync(c => c.Id == calendarId, cancellationToken).ConfigureAwait(false);
        if (calendar is null)
        {
            return AdminResult<HolidayCalendarDetails>.From(AdminResult.NotFound());
        }

        var years = await db.Holidays.AsNoTracking()
            .Where(h => h.CalendarId == calendarId)
            .Select(h => h.Date.Year)
            .Distinct()
            .OrderBy(y => y)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var current = Today.Year;
        var shown = year is { } wanted and >= HolidayRules.MinYear and <= HolidayRules.MaxYear
            ? wanted
            : years.Contains(current) || years.Count == 0 ? current : years[^1];
        var first = new DateOnly(shown, 1, 1);
        var last = new DateOnly(shown, 12, 31);
        var entries = await db.Holidays.AsNoTracking()
            .Where(h => h.CalendarId == calendarId && h.Date >= first && h.Date <= last)
            .OrderBy(h => h.Date)
            .Select(h => new HolidayEntry(h.Id, h.Date, h.Name))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var sites = await db.Sites.AsNoTracking()
            .Where(s => s.HolidayCalendarId == calendarId)
            .OrderBy(s => s.Name)
            .Select(s => s.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return AdminResult<HolidayCalendarDetails>.Ok(new HolidayCalendarDetails(
            calendar.Id, calendar.Name, calendar.RuleSet, HolidayRules.Find(calendar.RuleSet)?.Name,
            RowVersions.Get(db.HolidayCalendars.Entry(calendar)), shown, years, entries, sites));
    }

    public async Task<AdminResult<Guid>> CreateAsync(string? name, string? ruleSet, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "CreateHolidayCalendar");
        if (Check("CreateHolidayCalendar") is { } denied)
        {
            return AdminResult<Guid>.From(denied);
        }

        HolidayCalendar calendar;
        try
        {
            calendar = HolidayCalendar.Create(name!, ruleSet);
        }
        catch (DomainValidationException ex)
        {
            return AdminResult<Guid>.From(Invalid(ex));
        }

        if (await NameTakenAsync(calendar, cancellationToken).ConfigureAwait(false))
        {
            return AdminResult<Guid>.From(Duplicate());
        }

        db.HolidayCalendars.Add(calendar);
        var added = 0;
        if (calendar.RuleSet is { } rules)
        {
            foreach (var year in HolidayCoverage.YearsToCheck(Today))
            {
                foreach (var day in HolidayRules.Generate(rules, year))
                {
                    db.Holidays.Add(Holiday.Create(calendar.Id, day.Date, day.Name));
                    added++;
                }
            }
        }

        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.Succeeded)
        {
            return AdminResult<Guid>.From(saved);
        }

        LogCalendarChanged(calendar.Id, "created");
        if (added > 0)
        {
            LogEntriesAdded(calendar.Id, added, "generated");
        }

        return AdminResult<Guid>.Ok(calendar.Id);
    }

    public async Task<AdminResult> RenameAsync(Guid calendarId, string? name, string? rowVersion, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "RenameHolidayCalendar");
        if (Check("RenameHolidayCalendar") is { } denied)
        {
            return denied;
        }

        var calendar = await db.HolidayCalendars.FirstOrDefaultAsync(c => c.Id == calendarId, cancellationToken).ConfigureAwait(false);
        if (calendar is null)
        {
            return AdminResult.NotFound();
        }

        if (!RowVersions.TrySetOriginal(db.HolidayCalendars.Entry(calendar), rowVersion))
        {
            return Conflict("RenameHolidayCalendar", calendarId);
        }

        try
        {
            calendar.Rename(name!);
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }

        if (await NameTakenAsync(calendar, cancellationToken).ConfigureAwait(false))
        {
            return Duplicate();
        }

        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Outcome == AdminOutcome.Conflict)
        {
            return Conflict("RenameHolidayCalendar", calendarId);
        }

        if (saved.Succeeded)
        {
            LogCalendarChanged(calendarId, "renamed");
        }

        return saved;
    }

    public async Task<AdminResult> DeleteAsync(Guid calendarId, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "DeleteHolidayCalendar");
        if (Check("DeleteHolidayCalendar") is { } denied)
        {
            return denied;
        }

        var calendar = await db.HolidayCalendars.FirstOrDefaultAsync(c => c.Id == calendarId, cancellationToken).ConfigureAwait(false);
        if (calendar is null)
        {
            return AdminResult.NotFound();
        }

        if (await db.Sites.AnyAsync(s => s.HolidayCalendarId == calendarId, cancellationToken).ConfigureAwait(false))
        {
            LogInUse(calendarId);
            return AdminResult.Invalid(string.Empty, "Sites use this calendar. Link them to another calendar (or none) first.");
        }

        // Entries are audited: remove them as tracked changes (no ExecuteDelete, no database cascade).
        var entries = await db.Holidays.Where(h => h.CalendarId == calendarId).ToListAsync(cancellationToken).ConfigureAwait(false);
        db.Holidays.RemoveRange(entries);
        db.HolidayCalendars.Remove(calendar);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogCalendarChanged(calendarId, "deleted");
        }

        return saved;
    }

    public async Task<AdminResult<HolidayAddOutcome>> GenerateYearAsync(Guid calendarId, int year, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "GenerateHolidays");
        if (Check("GenerateHolidays") is { } denied)
        {
            return AdminResult<HolidayAddOutcome>.From(denied);
        }

        var calendar = await db.HolidayCalendars.AsNoTracking().FirstOrDefaultAsync(c => c.Id == calendarId, cancellationToken).ConfigureAwait(false);
        if (calendar is null)
        {
            return AdminResult<HolidayAddOutcome>.From(AdminResult.NotFound());
        }

        if (calendar.RuleSet is not { } rules)
        {
            LogInvalid("RuleSet.None");
            return AdminResult<HolidayAddOutcome>.From(AdminResult.Invalid(
                string.Empty, "This calendar has no built-in rules. Import a file or add the holidays one by one."));
        }

        if (year is < HolidayRules.MinYear or > HolidayRules.MaxYear)
        {
            LogInvalid("Year.OutOfRange");
            return AdminResult<HolidayAddOutcome>.From(AdminResult.Invalid(
                "Year", $"Pick a year between {HolidayRules.MinYear} and {HolidayRules.MaxYear}."));
        }

        return await AddMissingAsync(calendarId, HolidayRules.Generate(rules, year), [], "generated", cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult<HolidayAddOutcome>> ImportAsync(Guid calendarId, string content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var _ = logger.BeginOperation(Module, "ImportHolidays");
        if (Check("ImportHolidays") is { } denied)
        {
            return AdminResult<HolidayAddOutcome>.From(denied);
        }

        if (!await db.HolidayCalendars.AnyAsync(c => c.Id == calendarId, cancellationToken).ConfigureAwait(false))
        {
            return AdminResult<HolidayAddOutcome>.From(AdminResult.NotFound());
        }

        var parsed = HolidayImportParser.Parse(content);
        if (parsed.Days.Count == 0)
        {
            LogInvalid("Import.Empty");
            var reason = parsed.Problems.Count > 0 ? " " + string.Join(" ", parsed.Problems.Take(3)) : string.Empty;
            return AdminResult<HolidayAddOutcome>.From(AdminResult.Invalid(
                "File", "No holidays were found in the file." + reason));
        }

        return await AddMissingAsync(calendarId, parsed.Days, parsed.Problems, "imported", cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> AddEntryAsync(Guid calendarId, DateOnly? date, string? name, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "AddHoliday");
        if (Check("AddHoliday") is { } denied)
        {
            return denied;
        }

        if (!await db.HolidayCalendars.AnyAsync(c => c.Id == calendarId, cancellationToken).ConfigureAwait(false))
        {
            return AdminResult.NotFound();
        }

        if (date is not { } day)
        {
            LogInvalid("Date.Required");
            return AdminResult.Invalid("Date", "Pick a date.");
        }

        Holiday holiday;
        try
        {
            holiday = Holiday.Create(calendarId, day, name!);
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }

        if (await db.Holidays.AnyAsync(h => h.CalendarId == calendarId && h.Date == day, cancellationToken).ConfigureAwait(false))
        {
            LogInvalid("Date.Duplicate");
            return AdminResult.Invalid("Date", "The calendar already has a holiday on this day.");
        }

        db.Holidays.Add(holiday);
        var saved = await SaveAsync("Date", "The calendar already has a holiday on this day.", cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogEntriesAdded(calendarId, 1, "added");
        }

        return saved;
    }

    public async Task<AdminResult> DeleteEntryAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "DeleteHoliday");
        if (Check("DeleteHoliday") is { } denied)
        {
            return denied;
        }

        var holiday = await db.Holidays.FirstOrDefaultAsync(h => h.Id == entryId, cancellationToken).ConfigureAwait(false);
        if (holiday is null)
        {
            return AdminResult.NotFound();
        }

        db.Holidays.Remove(holiday);
        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogEntryDeleted(holiday.CalendarId, entryId);
        }

        return saved;
    }

    public async Task<IReadOnlyList<MissingHolidayYear>> GetMissingAsync(CancellationToken cancellationToken = default) =>
        scope.IsGlobalAdmin
            ? await HolidayCoverage.FindMissingAsync(db, Today, cancellationToken).ConfigureAwait(false)
            : [];

    public async Task<AdminResult> SetReminderAsync(bool subscribed, CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginOperation(Module, "SetHolidayReminder");
        if (Check("SetHolidayReminder") is { } denied)
        {
            return denied;
        }

        if (actor.UserId is not { } userId)
        {
            return AdminResult.Forbidden();
        }

        var existing = await db.HolidayReminderSubscriptions.FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken).ConfigureAwait(false);
        if (subscribed == (existing is not null))
        {
            return AdminResult.Ok();
        }

        if (existing is null)
        {
            db.HolidayReminderSubscriptions.Add(HolidayReminderSubscription.Create(userId));
        }
        else
        {
            db.HolidayReminderSubscriptions.Remove(existing);
        }

        var saved = await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.Succeeded)
        {
            LogReminder(userId, subscribed ? "on" : "off");
        }

        // A double click that inserted twice: the unique index keeps one row, which is what was asked for.
        return saved.Outcome == AdminOutcome.Invalid ? AdminResult.Ok() : saved;
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    private async Task<AdminResult<HolidayAddOutcome>> AddMissingAsync(
        Guid calendarId, IReadOnlyList<GeneratedHoliday> days, IReadOnlyList<string> problems, string how, CancellationToken cancellationToken)
    {
        var first = days.Min(d => d.Date);
        var last = days.Max(d => d.Date);
        var existing = (await db.Holidays.AsNoTracking()
                .Where(h => h.CalendarId == calendarId && h.Date >= first && h.Date <= last)
                .Select(h => h.Date)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .ToHashSet();

        var added = 0;
        var present = 0;
        foreach (var day in days)
        {
            // Also skips a second entry for the same date inside the file (the first one wins).
            if (!existing.Add(day.Date))
            {
                present++;
                continue;
            }

            db.Holidays.Add(Holiday.Create(calendarId, day.Date, day.Name));
            added++;
        }

        if (added > 0)
        {
            var saved = await SaveAsync(string.Empty, "Someone else added holidays at the same time. Try again.", cancellationToken).ConfigureAwait(false);
            if (!saved.Succeeded)
            {
                return AdminResult<HolidayAddOutcome>.From(saved);
            }

            LogEntriesAdded(calendarId, added, how);
        }

        return AdminResult<HolidayAddOutcome>.Ok(new HolidayAddOutcome(added, present, problems));
    }

    private AdminResult? Check(string action)
    {
        if (scope.IsGlobalAdmin)
        {
            return null;
        }

        using var _ = logger.BeginOperation(Module, action);
        LogForbidden(action);
        return AdminResult.Forbidden();
    }

#pragma warning disable CA1304, CA1311, CA1862 // ToLower() is translated to SQL (LOWER) – culture overloads are not.
    private Task<bool> NameTakenAsync(HolidayCalendar calendar, CancellationToken cancellationToken)
    {
        var name = calendar.Name.ToLowerInvariant();
        return db.HolidayCalendars.AnyAsync(c => c.Id != calendar.Id && c.Name.ToLower() == name, cancellationToken);
    }
#pragma warning restore CA1304, CA1311, CA1862

    private Task<AdminResult> SaveAsync(CancellationToken cancellationToken) =>
        SaveAsync(nameof(HolidayCalendar.Name), NameTaken, cancellationToken);

    private async Task<AdminResult> SaveAsync(string duplicateField, string duplicateMessage, CancellationToken cancellationToken)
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
            LogInvalid("Duplicate");
            return AdminResult.Invalid(duplicateField, duplicateMessage);
        }
        catch (ReferenceConstraintViolationException)
        {
            // A site was linked to the calendar between the check and the delete.
            LogInUse(null);
            return AdminResult.Invalid(string.Empty, "A site was just linked to this calendar. Reload and try again.");
        }
    }

    private AdminResult Invalid(DomainValidationException ex)
    {
        var dot = ex.Code.IndexOf('.', StringComparison.Ordinal);
        LogInvalid(ex.Code);
        return AdminResult.Invalid(dot > 0 ? ex.Code[..dot] : string.Empty, ex.Message);
    }

    private AdminResult Duplicate()
    {
        LogInvalid("Name.Duplicate");
        return AdminResult.Invalid(nameof(HolidayCalendar.Name), NameTaken);
    }

    private AdminResult Conflict(string action, Guid id)
    {
        LogConflict(action, id);
        return AdminResult.Conflict();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Holiday calendar {HolidayCalendarId} {Change}")]
    private partial void LogCalendarChanged(Guid holidayCalendarId, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "Holiday calendar {HolidayCalendarId}: {Count} holidays {How}")]
    private partial void LogEntriesAdded(Guid holidayCalendarId, int count, string how);

    [LoggerMessage(Level = LogLevel.Information, Message = "Holiday calendar {HolidayCalendarId}: holiday {HolidayId} deleted")]
    private partial void LogEntryDeleted(Guid holidayCalendarId, Guid holidayId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Holiday reminder e-mail switched {State} by user {TargetUserId}")]
    private partial void LogReminder(Guid targetUserId, string state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delete of holiday calendar {HolidayCalendarId} rejected: sites use it")]
    private partial void LogInUse(Guid? holidayCalendarId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} denied: Global Admins only")]
    private partial void LogForbidden(string adminAction);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin input rejected: {ValidationCode}")]
    private partial void LogInvalid(string validationCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {AdminAction} on {EntityId} rejected: changed by someone else (stale row version)")]
    private partial void LogConflict(string adminAction, Guid entityId);
}
