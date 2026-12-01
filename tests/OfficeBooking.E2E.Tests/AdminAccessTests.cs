using Microsoft.EntityFrameworkCore;
using OfficeBooking.E2E.Tests.Fixtures;
using static Microsoft.Playwright.Assertions;

namespace OfficeBooking.E2E.Tests;

/// <summary>
/// Who sees the admin area in the browser: a regular user gets no admin menu and the "Access denied" page; a site
/// admin sees the admin area, but only the own site (seeded: test.siteadmin.alpha → Site Alpha).
/// </summary>
[Collection(E2ECollection.Name)]
[Trait("Category", "E2E")]
public class AdminAccessTests(E2EAppFactory app)
{
    [Theory]
    [InlineData("/Admin")]
    [InlineData("/Admin/Sites")]
    [InlineData("/Admin/Logs")]
    [InlineData("/Admin/Settings")]
    public async Task RegularUser_HasNoAdminMenu_AndGetsAccessDenied(string url)
    {
        await using var session = await app.NewSessionAsync(Users.User1);
        var page = session.Page;

        Assert.Equal(200, await session.GotoAsync("/"));
        await Expect(page.GetByTestId("user-display-name")).Not.ToHaveTextAsync("Not signed in");
        await Expect(page.GetByTestId("admin-menu")).ToHaveCountAsync(0);

        Assert.Equal(403, await session.GotoAsync(url));
        await Expect(page.GetByRole(Microsoft.Playwright.AriaRole.Heading, new() { Name = "Access denied" })).ToBeVisibleAsync();
        await Expect(page.GetByTestId("admin-menu")).ToHaveCountAsync(0);
        session.AssertNoConsoleErrors(403);
    }

    [Fact]
    public async Task SiteAdmin_SeesOnlyTheOwnSite_AndIsDeniedTheOtherSiteAndGlobalPages()
    {
        Guid alphaId, betaId;
        await using (var scope = app.CreateDbScope(out var db))
        {
            alphaId = await db.Sites.Where(s => s.Name == "Site Alpha").Select(s => s.Id).SingleAsync();
            betaId = await db.Sites.Where(s => s.Name == "Site Beta").Select(s => s.Id).SingleAsync();
        }

        await using var session = await app.NewSessionAsync(Users.SiteAdminAlpha);
        var page = session.Page;

        // Admin home: role + scope list with the own site only.
        Assert.Equal(200, await session.GotoAsync("/Admin"));
        await Expect(page.GetByTestId("admin-menu")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("admin-scope-site")).ToHaveTextAsync([new System.Text.RegularExpressions.Regex("Site Alpha")]);

        // Site list: Alpha only, no "New site".
        await page.GetByTestId("admin-menu").ClickAsync();
        await page.GetByTestId("admin-menu").Locator("a.dropdown-item[href='/Admin/Sites']").ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/Admin/Sites$"));
        var rows = page.GetByTestId("site-row");
        await Expect(rows.Filter(new() { HasText = "Site Alpha" })).ToHaveCountAsync(1);
        await Expect(rows.Filter(new() { HasText = "Site Beta" })).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("site-create")).ToHaveCountAsync(0);

        // Own site opens; the other site and global pages are denied.
        Assert.Equal(200, await session.GotoAsync($"/Admin/Sites/Details/{alphaId}"));
        await Expect(page.GetByTestId("site-name")).ToHaveTextAsync("Site Alpha");
        foreach (var url in new[] { $"/Admin/Sites/Details/{betaId}", $"/Admin/Sites/Edit/{betaId}", "/Admin/Sites/Create", "/Admin/Settings" })
        {
            Assert.True(await session.GotoAsync(url) == 403, $"Expected 403 for {url}");
            await Expect(page.GetByRole(Microsoft.Playwright.AriaRole.Heading, new() { Name = "Access denied" })).ToBeVisibleAsync();
        }

        session.AssertNoConsoleErrors(403);
    }
}
