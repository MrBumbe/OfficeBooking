using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Holidays;

namespace OfficeBooking.Domain.Tests.Holidays;

public class HolidayRulesTests
{
    [Theory]
    [InlineData(2000, 4, 23)]
    [InlineData(2008, 3, 23)]
    [InlineData(2011, 4, 24)]
    [InlineData(2019, 4, 21)]
    [InlineData(2024, 3, 31)]
    [InlineData(2025, 4, 20)]
    [InlineData(2026, 4, 5)]
    [InlineData(2027, 3, 28)]
    [InlineData(2038, 4, 25)]
    public void EasterSunday_MatchesKnownDates(int year, int month, int day) =>
        Assert.Equal(new DateOnly(year, month, day), HolidayRules.EasterSunday(year));

    [Fact]
    public void Sweden2026_HasOfficialAndDeFactoClosedDays()
    {
        var days = HolidayRules.Generate("SE", 2026).ToDictionary(d => d.Date, d => d.Name);

        Assert.Equal(16, days.Count);
        Assert.Equal("New Year's Day", days[new DateOnly(2026, 1, 1)]);
        Assert.Equal("Epiphany", days[new DateOnly(2026, 1, 6)]);
        Assert.Equal("Good Friday", days[new DateOnly(2026, 4, 3)]);
        Assert.Equal("Easter Sunday", days[new DateOnly(2026, 4, 5)]);
        Assert.Equal("Easter Monday", days[new DateOnly(2026, 4, 6)]);
        Assert.Equal("May Day", days[new DateOnly(2026, 5, 1)]);
        Assert.Equal("Ascension Day", days[new DateOnly(2026, 5, 14)]);
        Assert.Equal("Whit Sunday", days[new DateOnly(2026, 5, 24)]);
        Assert.Equal("National Day of Sweden", days[new DateOnly(2026, 6, 6)]);
        Assert.Equal("Midsummer Eve", days[new DateOnly(2026, 6, 19)]);
        Assert.Equal("Midsummer Day", days[new DateOnly(2026, 6, 20)]);
        Assert.Equal("All Saints' Day", days[new DateOnly(2026, 10, 31)]);
        Assert.Equal("Christmas Eve", days[new DateOnly(2026, 12, 24)]);
        Assert.Equal("Christmas Day", days[new DateOnly(2026, 12, 25)]);
        Assert.Equal("Boxing Day", days[new DateOnly(2026, 12, 26)]);
        Assert.Equal("New Year's Eve", days[new DateOnly(2026, 12, 31)]);
    }

    [Theory]
    [InlineData(2026, 6, 19, 6, 20, 10, 31)]
    [InlineData(2027, 6, 25, 6, 26, 11, 6)]
    [InlineData(2028, 6, 23, 6, 24, 11, 4)]
    [InlineData(2031, 6, 20, 6, 21, 11, 1)]
    public void Sweden_MovableDays_FollowTheWeekdayRules(int year, int eveMonth, int eveDay, int dayMonth, int dayDay, int saintsMonth, int saintsDay)
    {
        var days = HolidayRules.Generate("SE", year).ToDictionary(d => d.Name, d => d.Date);

        Assert.Equal(new DateOnly(year, eveMonth, eveDay), days["Midsummer Eve"]);
        Assert.Equal(DayOfWeek.Friday, days["Midsummer Eve"].DayOfWeek);
        Assert.Equal(new DateOnly(year, dayMonth, dayDay), days["Midsummer Day"]);
        Assert.Equal(new DateOnly(year, saintsMonth, saintsDay), days["All Saints' Day"]);
        Assert.Equal(DayOfWeek.Saturday, days["All Saints' Day"].DayOfWeek);
    }

    [Theory]
    [InlineData(2025)]
    [InlineData(2026)]
    [InlineData(2027)]
    [InlineData(2030)]
    public void EasterBasedDays_KeepTheirDistanceToEaster(int year)
    {
        var easter = HolidayRules.EasterSunday(year);
        var se = HolidayRules.Generate("SE", year).ToDictionary(d => d.Name, d => d.Date);
        var by = HolidayRules.Generate("DE-BY", year).ToDictionary(d => d.Name, d => d.Date);

        Assert.Equal(easter.AddDays(-2), se["Good Friday"]);
        Assert.Equal(easter.AddDays(39), se["Ascension Day"]);
        Assert.Equal(DayOfWeek.Thursday, se["Ascension Day"].DayOfWeek);
        Assert.Equal(easter.AddDays(49), se["Whit Sunday"]);
        Assert.Equal(easter.AddDays(50), by["Whit Monday"]);
        Assert.Equal(DayOfWeek.Monday, by["Whit Monday"].DayOfWeek);
        Assert.Equal(easter.AddDays(60), by["Corpus Christi"]);
        Assert.Equal(DayOfWeek.Thursday, by["Corpus Christi"].DayOfWeek);
    }

    [Fact]
    public void Germany_National2026_HasNineHolidays()
    {
        var days = HolidayRules.Generate("DE", 2026);

        Assert.Equal(9, days.Count);
        Assert.Contains(days, d => d.Date == new DateOnly(2026, 10, 3) && d.Name == "German Unity Day");
        Assert.Contains(days, d => d.Date == new DateOnly(2026, 5, 25) && d.Name == "Whit Monday");
        Assert.DoesNotContain(days, d => d.Name == "Christmas Eve");
    }

    [Fact]
    public void Germany_ReformationDay2017_WasNationwide()
    {
        Assert.Contains(HolidayRules.Generate("DE", 2017), d => d.Date == new DateOnly(2017, 10, 31));
        Assert.Contains(HolidayRules.Generate("DE-BY", 2017), d => d.Date == new DateOnly(2017, 10, 31));
        Assert.DoesNotContain(HolidayRules.Generate("DE", 2018), d => d.Date == new DateOnly(2018, 10, 31));
    }

    [Theory]
    [InlineData("DE-BW", 2026, 12)] // + Epiphany, Corpus Christi, All Saints' Day
    [InlineData("DE-BY", 2026, 13)] // + Epiphany, Corpus Christi, Assumption Day, All Saints' Day
    [InlineData("DE-BE", 2026, 10)] // + International Women's Day
    [InlineData("DE-BE", 2025, 11)] // + International Women's Day, Liberation Day (one-off)
    [InlineData("DE-BE", 2018, 9)]  // Women's Day only from 2019
    [InlineData("DE-BB", 2026, 12)] // + Easter Sunday, Whit Sunday, Reformation Day
    [InlineData("DE-HB", 2026, 10)] // + Reformation Day (from 2018)
    [InlineData("DE-HH", 2016, 9)]
    [InlineData("DE-HE", 2026, 10)] // + Corpus Christi
    [InlineData("DE-MV", 2026, 11)] // + Women's Day (from 2023), Reformation Day
    [InlineData("DE-MV", 2022, 10)]
    [InlineData("DE-NI", 2026, 10)]
    [InlineData("DE-NW", 2026, 11)] // + Corpus Christi, All Saints' Day
    [InlineData("DE-RP", 2026, 11)]
    [InlineData("DE-SL", 2026, 12)] // + Corpus Christi, Assumption Day, All Saints' Day
    [InlineData("DE-SN", 2026, 11)] // + Reformation Day, Day of Repentance and Prayer
    [InlineData("DE-ST", 2026, 11)] // + Epiphany, Reformation Day
    [InlineData("DE-SH", 2026, 10)]
    [InlineData("DE-TH", 2026, 11)] // + World Children's Day (from 2019), Reformation Day
    [InlineData("DE-TH", 2018, 10)]
    public void GermanStates_AddTheirOwnHolidays(string ruleSet, int year, int count)
    {
        var days = HolidayRules.Generate(ruleSet, year);

        Assert.Equal(count, days.Count);
        Assert.Equal(days.Count, days.Select(d => d.Date).Distinct().Count());
        Assert.True(days.SequenceEqual(days.OrderBy(d => d.Date)));
    }

    [Theory]
    [InlineData(2022, 16)] // 23 Nov is a Wednesday → the week before
    [InlineData(2026, 18)]
    [InlineData(2027, 17)]
    public void Saxony_DayOfRepentance_IsTheWednesdayBefore23November(int year, int day)
    {
        var date = HolidayRules.Generate("DE-SN", year).Single(d => d.Name == "Day of Repentance and Prayer").Date;

        Assert.Equal(new DateOnly(year, 11, day), date);
        Assert.Equal(DayOfWeek.Wednesday, date.DayOfWeek);
    }

    [Fact]
    public void RuleSets_CoverSwedenGermanyAndAll16States()
    {
        Assert.Equal(18, HolidayRules.RuleSets.Count);
        Assert.Equal("Germany – Bavaria", HolidayRules.Find("de-by")!.Name);
        Assert.Null(HolidayRules.Find("FR"));
        Assert.All(HolidayRules.RuleSets, r => Assert.NotEmpty(HolidayRules.Generate(r.Key, 2026)));
    }

    [Fact]
    public void Generate_RejectsUnknownRulesAndYearsOutOfRange()
    {
        Assert.Throws<ArgumentException>(() => HolidayRules.Generate("XX", 2026));
        Assert.Throws<ArgumentOutOfRangeException>(() => HolidayRules.Generate("SE", 1999));
        Assert.Throws<ArgumentOutOfRangeException>(() => HolidayRules.Generate("SE", 2101));
    }

    [Fact]
    public void Calendar_ValidatesNameAndRuleSet()
    {
        var calendar = HolidayCalendar.Create("  Sweden ", "se");
        Assert.Equal("Sweden", calendar.Name);
        Assert.Equal("SE", calendar.RuleSet);
        Assert.Null(HolidayCalendar.Create("Imported", "  ").RuleSet);

        Assert.Throws<DomainValidationException>(() => HolidayCalendar.Create(" ", null));
        Assert.Throws<DomainValidationException>(() => HolidayCalendar.Create("France", "FR"));
        Assert.Throws<DomainValidationException>(() => HolidayCalendar.Create(new string('x', HolidayCalendar.NameMaxLength + 1), null));
    }

    [Fact]
    public void Entries_RejectEmptyNamesAndImplausibleYears()
    {
        var calendarId = Guid.CreateVersion7();
        Assert.Equal("Christmas Eve", Holiday.Create(calendarId, new DateOnly(2026, 12, 24), " Christmas Eve ").Name);

        Assert.Throws<DomainValidationException>(() => Holiday.Create(calendarId, new DateOnly(2026, 12, 24), ""));
        Assert.Throws<DomainValidationException>(() => Holiday.Create(calendarId, new DateOnly(202, 12, 24), "Typo"));
        Assert.Throws<DomainValidationException>(() => SiteClosureDay.Create(Guid.CreateVersion7(), new DateOnly(2026, 12, 23), " "));
        Assert.Throws<DomainValidationException>(() => SiteHolidayOptOut.Create(Guid.Empty, new DateOnly(2026, 12, 24)));
    }

    [Fact]
    public void ReminderDelivery_RetriesFailuresOnly()
    {
        var now = new DateTimeOffset(2026, 10, 1, 7, 0, 0, TimeSpan.Zero);
        var delivery = HolidayReminderDelivery.Create(Guid.CreateVersion7(), 2027);

        delivery.RecordFailure(now, "SmtpException: down");
        Assert.False(delivery.IsRetryDue(now.AddMinutes(10), 5, TimeSpan.FromMinutes(30)));
        Assert.True(delivery.IsRetryDue(now.AddMinutes(30), 5, TimeSpan.FromMinutes(30)));

        delivery.MarkSent(now.AddMinutes(30));
        Assert.False(delivery.IsRetryDue(now.AddDays(1), 5, TimeSpan.Zero));
        Assert.Equal(2, delivery.Attempts);
        Assert.Throws<DomainValidationException>(() => HolidayReminderDelivery.Create(Guid.CreateVersion7(), 1990));
    }

    [Fact]
    public void Site_LinksToACalendar()
    {
        var site = OfficeBooking.Domain.Locations.Site.Create("Site Alpha", "ALPHA", "Europe/Stockholm");
        var calendarId = Guid.CreateVersion7();

        site.SetHolidayCalendar(calendarId);
        Assert.Equal(calendarId, site.HolidayCalendarId);
        site.SetHolidayCalendar(null);
        Assert.Null(site.HolidayCalendarId);
    }
}
