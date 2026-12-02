namespace OfficeBooking.Domain.Holidays;

/// <summary>A public holiday produced by a built-in rule set (not yet stored).</summary>
public sealed record GeneratedHoliday(DateOnly Date, string Name);

/// <summary>A built-in rule set a holiday calendar can be generated from (T33, ADR-063).</summary>
/// <param name="Key">Stored on the calendar: <c>SE</c>, <c>DE</c>, <c>DE-BY</c> …</param>
/// <param name="Name">Shown to the admin: "Sweden", "Germany – Bavaria".</param>
public sealed record HolidayRuleSet(string Key, string Name);

/// <summary>
/// Built-in public holiday rules (T33, ADR-063): Sweden (official holidays plus the de facto closed Midsummer Eve,
/// Christmas Eve and New Year's Eve) and Germany (national holidays, or national + one federal state). The dates are
/// generated per year and stored in a calendar – nothing is computed at booking time. Names are English (owner
/// 2026-12-02); admins may rename or remove entries afterwards, and a site can switch single holidays off.
/// </summary>
public static class HolidayRules
{
    /// <summary>Earliest and latest year that can be generated.</summary>
    public const int MinYear = 2000;

    /// <inheritdoc cref="MinYear"/>
    public const int MaxYear = 2100;

    public const string Sweden = "SE";

    public const string Germany = "DE";

    /// <summary>German federal states: ISO 3166-2 suffix → English name.</summary>
    private static readonly (string Code, string Name)[] GermanStates =
    [
        ("BW", "Baden-Württemberg"),
        ("BY", "Bavaria"),
        ("BE", "Berlin"),
        ("BB", "Brandenburg"),
        ("HB", "Bremen"),
        ("HH", "Hamburg"),
        ("HE", "Hesse"),
        ("MV", "Mecklenburg-Western Pomerania"),
        ("NI", "Lower Saxony"),
        ("NW", "North Rhine-Westphalia"),
        ("RP", "Rhineland-Palatinate"),
        ("SL", "Saarland"),
        ("SN", "Saxony"),
        ("ST", "Saxony-Anhalt"),
        ("SH", "Schleswig-Holstein"),
        ("TH", "Thuringia"),
    ];

    /// <summary>Every rule set, in the order offered to the admin.</summary>
    public static readonly IReadOnlyList<HolidayRuleSet> RuleSets =
    [
        new(Sweden, "Sweden"),
        new(Germany, "Germany (national holidays only)"),
        .. GermanStates.Select(s => new HolidayRuleSet($"{Germany}-{s.Code}", $"Germany – {s.Name}")),
    ];

    /// <summary>The rule set with this key (case-insensitive), or <c>null</c>.</summary>
    public static HolidayRuleSet? Find(string? key) =>
        key is null ? null : RuleSets.FirstOrDefault(r => string.Equals(r.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The holidays of <paramref name="year"/> for a rule set, ordered by date.</summary>
    /// <exception cref="ArgumentException">Unknown rule set.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Year outside <see cref="MinYear"/>–<see cref="MaxYear"/>.</exception>
    public static IReadOnlyList<GeneratedHoliday> Generate(string ruleSet, int year)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(year, MinYear);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(year, MaxYear);
        var key = Find(ruleSet)?.Key ?? throw new ArgumentException($"Unknown holiday rule set '{ruleSet}'.", nameof(ruleSet));

        var days = key == Sweden ? SwedishHolidays(year) : GermanHolidays(year, key.Length > 3 ? key[3..] : null);
        return [.. days.OrderBy(d => d.Date)];
    }

    /// <summary>Easter Sunday (Gregorian calendar, anonymous Gregorian algorithm).</summary>
    public static DateOnly EasterSunday(int year)
    {
        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = ((19 * a) + b - d - g + 15) % 30;
        var i = c / 4;
        var k = c % 4;
        var l = (32 + (2 * e) + (2 * i) - h - k) % 7;
        var m = (a + (11 * h) + (22 * l)) / 451;
        var month = (h + l - (7 * m) + 114) / 31;
        var day = ((h + l - (7 * m) + 114) % 31) + 1;
        return new DateOnly(year, month, day);
    }

    private static List<GeneratedHoliday> SwedishHolidays(int year)
    {
        var easter = EasterSunday(year);
        return
        [
            new(new DateOnly(year, 1, 1), "New Year's Day"),
            new(new DateOnly(year, 1, 6), "Epiphany"),
            new(easter.AddDays(-2), "Good Friday"),
            new(easter, "Easter Sunday"),
            new(easter.AddDays(1), "Easter Monday"),
            new(new DateOnly(year, 5, 1), "May Day"),
            new(easter.AddDays(39), "Ascension Day"),
            new(easter.AddDays(49), "Whit Sunday"),
            new(new DateOnly(year, 6, 6), "National Day of Sweden"),

            // De facto closed (not official public holidays): Midsummer Eve, Christmas Eve, New Year's Eve.
            new(FirstOnOrAfter(new DateOnly(year, 6, 19), DayOfWeek.Friday), "Midsummer Eve"),
            new(FirstOnOrAfter(new DateOnly(year, 6, 20), DayOfWeek.Saturday), "Midsummer Day"),
            new(FirstOnOrAfter(new DateOnly(year, 10, 31), DayOfWeek.Saturday), "All Saints' Day"),
            new(new DateOnly(year, 12, 24), "Christmas Eve"),
            new(new DateOnly(year, 12, 25), "Christmas Day"),
            new(new DateOnly(year, 12, 26), "Boxing Day"),
            new(new DateOnly(year, 12, 31), "New Year's Eve"),
        ];
    }

    /// <summary>German national holidays plus those of <paramref name="state"/> (ISO suffix, <c>null</c> = none).</summary>
    private static List<GeneratedHoliday> GermanHolidays(int year, string? state)
    {
        var easter = EasterSunday(year);
        var days = new List<GeneratedHoliday>
        {
            new(new DateOnly(year, 1, 1), "New Year's Day"),
            new(easter.AddDays(-2), "Good Friday"),
            new(easter.AddDays(1), "Easter Monday"),
            new(new DateOnly(year, 5, 1), "Labour Day"),
            new(easter.AddDays(39), "Ascension Day"),
            new(easter.AddDays(50), "Whit Monday"),
            new(new DateOnly(year, 10, 3), "German Unity Day"),
            new(new DateOnly(year, 12, 25), "Christmas Day"),
            new(new DateOnly(year, 12, 26), "Boxing Day"),
        };

        // 2017: the 500th anniversary of the Reformation was a holiday in every state.
        var reformationDay = year == 2017 || state switch
        {
            "BB" or "MV" or "SN" or "ST" or "TH" => true,
            "HB" or "HH" or "NI" or "SH" => year >= 2018,
            _ => false,
        };

        if (state is null)
        {
            if (reformationDay)
            {
                days.Add(new(new DateOnly(year, 10, 31), "Reformation Day"));
            }

            return days;
        }

        if (state is "BW" or "BY" or "ST")
        {
            days.Add(new(new DateOnly(year, 1, 6), "Epiphany"));
        }

        if ((state == "BE" && year >= 2019) || (state == "MV" && year >= 2023))
        {
            days.Add(new(new DateOnly(year, 3, 8), "International Women's Day"));
        }

        if (state == "BB")
        {
            days.Add(new(easter, "Easter Sunday"));
            days.Add(new(easter.AddDays(49), "Whit Sunday"));
        }

        if (state == "BE" && (year is 2020 or 2025))
        {
            // One-off holidays: 75th and 80th anniversary of the end of World War II.
            days.Add(new(new DateOnly(year, 5, 8), "Liberation Day"));
        }

        if (state is "BW" or "BY" or "HE" or "NW" or "RP" or "SL")
        {
            days.Add(new(easter.AddDays(60), "Corpus Christi"));
        }

        if (state is "BY" or "SL")
        {
            // Bavaria: only in municipalities with a Catholic majority – a site elsewhere switches it off.
            days.Add(new(new DateOnly(year, 8, 15), "Assumption Day"));
        }

        if (state == "TH" && year >= 2019)
        {
            days.Add(new(new DateOnly(year, 9, 20), "World Children's Day"));
        }

        if (reformationDay)
        {
            days.Add(new(new DateOnly(year, 10, 31), "Reformation Day"));
        }

        if (state is "BW" or "BY" or "NW" or "RP" or "SL")
        {
            days.Add(new(new DateOnly(year, 11, 1), "All Saints' Day"));
        }

        if (state == "SN")
        {
            // The Wednesday before 23 November.
            days.Add(new(FirstOnOrAfter(new DateOnly(year, 11, 16), DayOfWeek.Wednesday), "Day of Repentance and Prayer"));
        }

        return days;
    }

    private static DateOnly FirstOnOrAfter(DateOnly date, DayOfWeek day) =>
        date.AddDays(((int)day - (int)date.DayOfWeek + 7) % 7);
}
