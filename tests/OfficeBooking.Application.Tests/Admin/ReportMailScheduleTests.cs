using OfficeBooking.Application.Admin.Reports;

namespace OfficeBooking.Application.Tests.Admin;

/// <summary>
/// Report e-mail (T30, ADR-056): the first open day and send time per site time zone (incl. DST), the catch-up window,
/// the e-mail text (links only, HTML-encoded, virtual directory kept) and the configuration checks.
/// </summary>
public class ReportMailScheduleTests
{
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    [Theory]
    [InlineData(2027, 3, false, 1)]  // Monday
    [InlineData(2027, 5, false, 3)]  // Saturday 1 May → Monday 3 May
    [InlineData(2027, 8, false, 2)]  // Sunday 1 August → Monday 2 August
    [InlineData(2027, 5, true, 1)]   // weekends allowed: the 1st
    public void FirstOpenDay_SkipsWeekends_UnlessAllowed(int year, int month, bool allowWeekends, int expectedDay) =>
        Assert.Equal(new DateOnly(year, month, expectedDay), ReportMailSchedule.FirstOpenDay(new DateOnly(year, month, 1), allowWeekends));

    [Fact]
    public void Current_IsTheMonthBefore_SentAtTheLocalTime_WinterAndSummer()
    {
        var (month, sendAt) = ReportMailSchedule.Current(new DateTimeOffset(2027, 3, 15, 12, 0, 0, TimeSpan.Zero), Stockholm, false, new TimeOnly(7, 0));
        Assert.Equal(new DateOnly(2027, 2, 1), month);
        Assert.Equal(new DateTimeOffset(2027, 3, 1, 6, 0, 0, TimeSpan.Zero), sendAt); // CET

        (month, sendAt) = ReportMailSchedule.Current(new DateTimeOffset(2027, 5, 10, 12, 0, 0, TimeSpan.Zero), Stockholm, false, new TimeOnly(7, 0));
        Assert.Equal(new DateOnly(2027, 4, 1), month);
        Assert.Equal(new DateTimeOffset(2027, 5, 3, 5, 0, 0, TimeSpan.Zero), sendAt); // CEST, Monday 3 May
    }

    [Fact]
    public void Current_UsesTheSitesCalendar_NotUtc()
    {
        // 1 March 03:00 UTC is still 28 February in New York: the e-mail of the month before is January's.
        var (month, _) = ReportMailSchedule.Current(new DateTimeOffset(2027, 3, 1, 3, 0, 0, TimeSpan.Zero), NewYork, false, new TimeOnly(7, 0));
        Assert.Equal(new DateOnly(2027, 1, 1), month);
    }

    [Fact]
    public void LocalToUtc_MovesATimeThatDoesNotExist()
    {
        // 28 March 2027 02:30 does not exist in Stockholm (clocks jump 02:00 → 03:00).
        var utc = ReportMailSchedule.LocalToUtc(new DateOnly(2027, 3, 28), new TimeOnly(2, 30), Stockholm);
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 1, 0, 0, TimeSpan.Zero), utc);
    }

    [Fact]
    public void IsDue_WithinTheCatchUpWindowOnly()
    {
        var at = new DateTimeOffset(2027, 3, 1, 6, 0, 0, TimeSpan.Zero);
        Assert.False(ReportMailSchedule.IsDue(at.AddMinutes(-1), at, TimeSpan.FromDays(2)));
        Assert.True(ReportMailSchedule.IsDue(at, at, TimeSpan.FromDays(2)));
        Assert.True(ReportMailSchedule.IsDue(at.AddDays(2).AddMinutes(-1), at, TimeSpan.FromDays(2)));
        Assert.False(ReportMailSchedule.IsDue(at.AddDays(2), at, TimeSpan.FromDays(2)));
    }

    [Fact]
    public void Message_HoldsLinksOnly_EncodesNames_AndKeepsTheVirtualDirectory()
    {
        var siteId = Guid.CreateVersion7();
        var options = new ReportMailOptions { Enabled = true, BaseUrl = "https://booking.company.example/ob" };
        var message = ReportMailMessage.Build(
            "jane.doe@company.example", "Jane <Doe>", [new ReportMailLink(siteId, "Site <Alpha> & Co", new DateOnly(2027, 2, 1))], options.BaseUri(), "Acme <Desks>");

        var link = $"https://booking.company.example/ob/Admin/Reports/View?site={siteId:D}&month=2027-02";
        Assert.Equal("Acme <Desks>: monthly desk booking report – February 2027", message.Subject);
        Assert.EndsWith("\r\nAcme <Desks>\r\n", message.TextBody, StringComparison.Ordinal);
        Assert.Contains(">Acme &lt;Desks&gt;</p>", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains(link, message.TextBody, StringComparison.Ordinal);
        Assert.Contains("https://booking.company.example/ob/Admin/Reports\r\n", message.TextBody, StringComparison.Ordinal);
        Assert.Contains($"href=\"{link.Replace("&", "&amp;", StringComparison.Ordinal)}\"", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Site &lt;Alpha&gt; &amp; Co", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Hello Jane &lt;Doe&gt;", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<Alpha>", message.HtmlBody, StringComparison.Ordinal);
        Assert.Equal(("jane.doe@company.example", "Jane <Doe>"), (message.ToAddress, message.ToName));
    }

    [Fact]
    public void Message_SeveralSites_ListsEachLink()
    {
        var baseUri = new ReportMailOptions { BaseUrl = "https://booking.company.example/" }.BaseUri();
        var message = ReportMailMessage.Build("a@company.example", "A", [
            new ReportMailLink(Guid.CreateVersion7(), "Site Alpha", new DateOnly(2027, 2, 1)),
            new ReportMailLink(Guid.CreateVersion7(), "Site Beta", new DateOnly(2027, 2, 1)),
        ], baseUri, "OfficeBooking");

        Assert.Contains("reports are ready", message.TextBody, StringComparison.Ordinal);
        Assert.Equal(2, message.HtmlBody.Split("<li>").Length - 1);
        Assert.Throws<ArgumentException>(() => ReportMailMessage.Build("a@company.example", "A", [], baseUri, "OfficeBooking"));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("booking.company.example", false)]
    [InlineData("ftp://booking.company.example/", false)]
    [InlineData("https://booking.company.example/?x=1", false)]
    [InlineData("https://booking.company.example/", true)]
    [InlineData("http://server01/ob", true)]
    public void Options_RequireAnAbsoluteBaseUrl_WhenEnabled(string? baseUrl, bool valid)
    {
        Assert.Equal(valid, new ReportMailOptions { Enabled = true, BaseUrl = baseUrl }.Validate().Count == 0);
        Assert.Empty(new ReportMailOptions { Enabled = false, BaseUrl = baseUrl }.Validate());
    }

    [Fact]
    public void Options_RejectNonsenseRetries()
    {
        var errors = new ReportMailOptions
        {
            Enabled = true,
            BaseUrl = "https://booking.company.example/",
            MaxAttempts = 0,
            CatchUpWindow = TimeSpan.Zero,
            RetryDelay = TimeSpan.FromMinutes(-1),
        }.Validate();
        Assert.Equal(3, errors.Count);
    }
}
