namespace OfficeBooking.Application.Holidays;

/// <summary>A calendar in the Global Admin list.</summary>
/// <remarks>
/// <para><c>RuleSetName</c>: Built-in rule set ("Sweden"), or <c>null</c> for an imported/hand-made calendar.</para>
/// <para><c>Years</c>: Years that have at least one entry, ascending.</para>
/// <para><c>SiteCount</c>: Sites linked to the calendar (active or not).</para>
/// </remarks>
public sealed record HolidayCalendarListItem(
    Guid Id, string Name, string? RuleSetName, IReadOnlyList<int> Years, int EntryCount, int SiteCount)
{
    public bool CanDelete => SiteCount == 0;
}

/// <summary>A year missing from a calendar that an active site uses (reminder, T33).</summary>
public sealed record MissingHolidayYear(Guid CalendarId, string CalendarName, int Year, IReadOnlyList<string> SiteNames);

/// <summary>The Global Admin overview: calendars, missing years and the user's reminder e-mail setting.</summary>
/// <remarks>
/// <para><c>ReminderSubscribed</c>: The user gets the reminder e-mail.</para>
/// <para><c>Email</c>: The user's address from the directory; <c>null</c> = nothing can be sent.</para>
/// <para><c>SendingEnabled</c>: The server sends e-mail (<c>ReportMail:Enabled</c>).</para>
/// </remarks>
public sealed record HolidayCalendarOverview(
    IReadOnlyList<HolidayCalendarListItem> Calendars,
    IReadOnlyList<MissingHolidayYear> Missing,
    bool ReminderSubscribed,
    string? Email,
    bool SendingEnabled);

/// <summary>One entry of a calendar.</summary>
public sealed record HolidayEntry(Guid Id, DateOnly Date, string Name);

/// <summary>A calendar with the entries of one year.</summary>
public sealed record HolidayCalendarDetails(
    Guid Id,
    string Name,
    string? RuleSet,
    string? RuleSetName,
    string RowVersion,
    int Year,
    IReadOnlyList<int> Years,
    IReadOnlyList<HolidayEntry> Entries,
    IReadOnlyList<string> SiteNames);

/// <summary>Outcome of generating or importing: entries added, dates that already had an entry, skipped lines.</summary>
public sealed record HolidayAddOutcome(int Added, int AlreadyPresent, IReadOnlyList<string> Problems);

/// <summary>A calendar a site can link to.</summary>
public sealed record HolidayCalendarOption(Guid Id, string Name);

/// <summary>A holiday of the site's calendar in the shown year; <see cref="IsOff"/> = switched off for this site.</summary>
public sealed record SiteHolidayItem(DateOnly Date, string Name, bool IsOff);

/// <summary>A closure day of the site.</summary>
public sealed record SiteClosureItem(Guid Id, DateOnly Date, string Name);

/// <summary>The holiday page of a site (Site Admin, T33).</summary>
public sealed record SiteHolidaySettings(
    Guid SiteId,
    string SiteName,
    Guid? CalendarId,
    string? CalendarName,
    IReadOnlyList<HolidayCalendarOption> Calendars,
    int Year,
    IReadOnlyList<int> Years,
    IReadOnlyList<SiteHolidayItem> Holidays,
    IReadOnlyList<SiteClosureItem> ClosureDays);
