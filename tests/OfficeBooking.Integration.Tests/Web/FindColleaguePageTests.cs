using System.Globalization;
using System.Net;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// "Find colleague" page (T17o): open to every signed-in user, in the main menu, shows display names only (never the
/// sign-in name) and links each booking to the booking page with the desk highlighted.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class FindColleaguePageTests(PostgresWebApplicationFactory factory)
{
    private const string User = "DOMAIN\\test.user1";

    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    private static readonly DateOnly Day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Stockholm).DateTime).AddDays(2);

    [Fact]
    public async Task Search_ShowsTheColleaguesBooking_WithALinkThatHighlightsTheDesk()
    {
        var (floorId, deskId, colleague) = await ArrangeAsync();
        using var user = new PageClient(factory, User);

        var html = await user.GetPageAsync($"/Colleagues?q={Uri.EscapeDataString(colleague.DisplayName)}");

        Assert.Contains("data-testid=\"nav-find-colleague\"", html, StringComparison.Ordinal);
        Assert.Contains(colleague.DisplayName, html, StringComparison.Ordinal);
        Assert.DoesNotContain(colleague.DomainUsername.Replace("\\", "\\\\", StringComparison.Ordinal), html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("zz.test.", html, StringComparison.OrdinalIgnoreCase); // sign-in names never shown
        Assert.Contains("data-testid=\"colleague-booking\"", html, StringComparison.Ordinal);
        var date = Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.Matches($"href=\"/[?]floor={floorId}&amp;date={date}&amp;slot=[^\"]*&amp;highlight={deskId}\"", html);
    }

    [Fact]
    public async Task Page_WithoutOrWithShortTerm_SearchesNothing()
    {
        using var user = new PageClient(factory, User);

        var (status, empty) = await user.GetAsync("/Colleagues");
        var shortTerm = await user.GetPageAsync("/Colleagues?q=a");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain("data-testid=\"colleague-results\"", empty, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"colleague-too-short\"", shortTerm, StringComparison.Ordinal);
    }

    private async Task<(Guid FloorId, Guid DeskId, Domain.Users.User Colleague)> ArrangeAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var arrange = scope;
        var (_, area, desks) = TestData.AddSiteWithDesks(db, 1);
        var colleague = TestData.AddUser(db);
        var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(Day.ToDateTime(new TimeOnly(8, 0)), Stockholm), TimeSpan.Zero);
        db.Bookings.Add(Booking.Create(desks[0].Id, colleague.Id, start, start.AddHours(9), DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        return (area.FloorId, desks[0].Id, colleague);
    }
}
