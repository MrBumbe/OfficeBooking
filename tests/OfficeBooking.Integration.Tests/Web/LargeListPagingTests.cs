using System.Net;
using System.Text.RegularExpressions;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Paging of lists that grow with the number of people (T25): the attendance per-person table (100 per page, "only few
/// or no days" filter, 10 in the warning card) and the people of a team page (100 per page).
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public partial class LargeListPagingTests(PostgresWebApplicationFactory factory)
{
    private const int MemberCount = 105;

    [Fact]
    public async Task Attendance_PagesThePerPersonTable_AndCapsTheLowAttendanceCard()
    {
        var (siteId, teamId, manager) = await ArrangeAsync();
        using var client = new PageClient(factory, manager.DomainUsername);

        var first = await client.GetPageAsync($"/Admin/Attendance?site={siteId}");
        var second = await client.GetPageAsync($"/Admin/Attendance?site={siteId}&p=2");
        var tooFar = await client.GetPageAsync($"/Admin/Attendance?site={siteId}&p=99");
        var lowOnly = await client.GetPageAsync($"/Admin/Attendance?site={siteId}&low=true");

        Assert.Contains($"data-testid=\"kpi-people\">{MemberCount}<", first, StringComparison.Ordinal);   // totals over everyone
        Assert.Equal(100, PersonRow().Count(first));
        Assert.Equal(MemberCount - 100, PersonRow().Count(second));
        Assert.Contains("data-testid=\"attendance-page\">2 / 2<", tooFar, StringComparison.Ordinal);     // clamped to the last page
        Assert.Equal(10, LowPerson().Count(first));
        Assert.Contains("data-testid=\"attendance-low-all\"", first, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"attendance-low-filter\"", lowOnly, StringComparison.Ordinal);
        Assert.Equal(100, PersonRow().Count(lowOnly));                                                   // nobody booked: all are "none"

        var team = await client.GetPageAsync($"/Admin/Attendance?site={siteId}&team={teamId}&p=2");
        Assert.Equal(MemberCount - 100, PersonRow().Count(team));
    }

    [Fact]
    public async Task TeamPage_PagesThePeople()
    {
        var (_, teamId, manager) = await ArrangeAsync();
        using var client = new PageClient(factory, manager.DomainUsername);

        var first = await client.GetPageAsync($"/Admin/Teams/{teamId}");
        var second = await client.GetPageAsync($"/Admin/Teams/{teamId}?p=2");

        Assert.Contains($"data-testid=\"team-people-total\">{MemberCount}<", first, StringComparison.Ordinal);
        Assert.Equal(100, TeamPerson().Count(first));
        Assert.Contains("data-testid=\"team-people-page\">1 / 2<", first, StringComparison.Ordinal);
        Assert.Equal(MemberCount - 100, TeamPerson().Count(second));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Admin/Teams/{teamId}?p=-3")).Status);
    }

    /// <summary>A site with a Site Manager and one team of <see cref="MemberCount"/> direct members (no bookings).</summary>
    private async Task<(Guid SiteId, Guid TeamId, User Manager)> ArrangeAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var (site, _, _) = TestData.AddSiteWithDesks(db, 1);
            var manager = TestData.AddUser(db);
            var groupManager = TestData.AddUser(db);
            db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteRole(manager.Id, AppRole.SiteManager, site.Id));
            var team = Team.Create(site.Id, groupManager.Id, "Large");
            db.Teams.Add(team);
            for (var i = 0; i < MemberCount; i++)
            {
                db.TeamMembers.Add(TeamMember.ForUser(team, TestData.AddUser(db).Id));
            }

            await db.SaveChangesAsync();
            return (site.Id, team.Id, manager);
        }
    }

    [GeneratedRegex("data-testid=\"person-row\"")]
    private static partial Regex PersonRow();

    [GeneratedRegex("data-testid=\"low-person\"")]
    private static partial Regex LowPerson();

    [GeneratedRegex("data-testid=\"team-person\"")]
    private static partial Regex TeamPerson();
}
