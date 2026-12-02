using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Holidays;

/// <summary>
/// A list of public holidays shared by sites (T33, ADR-063), e.g. "Sweden" or "Germany – Bavaria". Managed by Global
/// Admins: generated year by year from a built-in <see cref="RuleSet"/>, imported from iCal/CSV or edited by hand. Each
/// site links to at most one calendar. A calendar no site links to can be deleted (with its entries).
/// </summary>
public sealed class HolidayCalendar : AuditableEntity, IAudited
{
    public const int NameMaxLength = 100;
    public const int RuleSetMaxLength = 16;

    private HolidayCalendar()
    {
        Name = null!;
    }

    /// <summary>Unique (case-insensitive, checked by the application layer + unique index).</summary>
    public string Name { get; private set; }

    /// <summary>
    /// Built-in rule set the years are generated from (<see cref="HolidayRules.RuleSets"/>); <c>null</c> = entries are
    /// imported or entered by hand only.
    /// </summary>
    public string? RuleSet { get; private set; }

    public static HolidayCalendar Create(string name, string? ruleSet)
    {
        var calendar = new HolidayCalendar();
        calendar.Rename(name);
        if (!string.IsNullOrWhiteSpace(ruleSet))
        {
            calendar.RuleSet = HolidayRules.Find(ruleSet)?.Key
                ?? throw new DomainValidationException("RuleSet.Unknown", "Pick one of the built-in rule sets, or none.");
        }

        return calendar;
    }

    public void Rename(string name) => Name = Guard.Required(name, nameof(Name), NameMaxLength);
}

/// <summary>
/// One holiday of a <see cref="HolidayCalendar"/>: a whole day (owner 2026-12-02, no part days) with a name. At most one
/// entry per calendar and date. Deleted (audited) when the admin removes it.
/// </summary>
public sealed class Holiday : Entity, IAudited
{
    public const int NameMaxLength = 100;

    private Holiday()
    {
        Name = null!;
    }

    public Guid CalendarId { get; private set; }

    public DateOnly Date { get; private set; }

    public string Name { get; private set; }

    public static Holiday Create(Guid calendarId, DateOnly date, string name)
    {
        var holiday = new Holiday { CalendarId = Guard.NotEmpty(calendarId, nameof(CalendarId)), Date = CheckYear(date) };
        holiday.Rename(name);
        return holiday;
    }

    public void Rename(string name) => Name = Guard.Required(name, nameof(Name), NameMaxLength);

    /// <summary>Dates are limited to the years the rules support – a typo like 0202 is caught early.</summary>
    internal static DateOnly CheckYear(DateOnly date) =>
        date.Year is < HolidayRules.MinYear or > HolidayRules.MaxYear
            ? throw new DomainValidationException(
                "Date.OutOfRange", $"Pick a date between {HolidayRules.MinYear} and {HolidayRules.MaxYear}.")
            : date;
}

/// <summary>
/// A site switches one holiday of its calendar off (T33): the day is an ordinary working day there, e.g. Assumption Day
/// for a Bavarian site in a Protestant municipality. Keyed by date, so it survives a regenerated year. Deleted (audited)
/// when the holiday is switched on again.
/// </summary>
public sealed class SiteHolidayOptOut : Entity, IAudited
{
    private SiteHolidayOptOut()
    {
    }

    public Guid SiteId { get; private set; }

    public DateOnly Date { get; private set; }

    public static SiteHolidayOptOut Create(Guid siteId, DateOnly date) => new()
    {
        SiteId = Guard.NotEmpty(siteId, nameof(SiteId)),
        Date = Holiday.CheckYear(date),
    };
}

/// <summary>
/// A site-specific closure day (T33), e.g. a bridge day or a move. Behaves like a holiday: shown with its name, booking
/// needs a confirmation (ADR-063). Takes precedence over the calendar's name for the same date. Deleted (audited).
/// </summary>
public sealed class SiteClosureDay : Entity, IAudited
{
    public const int NameMaxLength = Holiday.NameMaxLength;

    private SiteClosureDay()
    {
        Name = null!;
    }

    public Guid SiteId { get; private set; }

    public DateOnly Date { get; private set; }

    public string Name { get; private set; }

    public static SiteClosureDay Create(Guid siteId, DateOnly date, string name) => new()
    {
        SiteId = Guard.NotEmpty(siteId, nameof(SiteId)),
        Date = Holiday.CheckYear(date),
        Name = Guard.Required(name, nameof(Name), NameMaxLength),
    };
}
