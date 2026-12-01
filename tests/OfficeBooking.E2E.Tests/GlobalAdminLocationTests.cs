using Microsoft.EntityFrameworkCore;
using OfficeBooking.E2E.Tests.Fixtures;
using OfficeBooking.Integration.Tests.Fixtures;
using static Microsoft.Playwright.Assertions;

namespace OfficeBooking.E2E.Tests;

/// <summary>
/// A global admin creates a site through the forms, renames it, adds a building, deactivates the site (confirm
/// dialog) and reactivates it.
/// </summary>
[Collection(E2ECollection.Name)]
[Trait("Category", "E2E")]
public class GlobalAdminLocationTests(E2EAppFactory app)
{
    [Fact]
    public async Task GlobalAdmin_CreatesEditsAndDeactivatesASite()
    {
        var suffix = TestData.UniqueSuffix();
        var name = "E2E Site " + suffix;
        await using var session = await app.NewSessionAsync(Users.GlobalAdmin);
        var page = session.Page;

        // Create.
        Assert.Equal(200, await session.GotoAsync("/Admin/Sites"));
        await page.GetByTestId("site-create").ClickAsync();
        var form = page.GetByTestId("site-form");
        await form.Locator("#Input_Name").FillAsync(name);
        await form.Locator("#Input_Code").FillAsync("E" + suffix[..6]);
        await form.Locator("#Input_TimeZoneId").SelectOptionAsync("Europe/Stockholm");
        await form.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Create site" }).ClickAsync();

        await Expect(page.GetByTestId("site-name")).ToHaveTextAsync(name);
        await Expect(page.GetByTestId("site-timezone")).ToHaveTextAsync("Europe/Stockholm");

        // Edit.
        var renamed = name + " (renamed)";
        await page.GetByTestId("site-edit").ClickAsync();
        await page.Locator("#Input_Name").FillAsync(renamed);
        await page.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.GetByTestId("site-name")).ToHaveTextAsync(renamed);

        // Add a building.
        await page.GetByTestId("building-create").ClickAsync();
        await page.Locator("#Input_Name").FillAsync("North Wing");
        await page.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Add building" }).ClickAsync();
        await Expect(page.GetByTestId("building-row").Filter(new() { HasText = "North Wing" })).ToHaveCountAsync(1);

        // Deactivate (confirm dialog) and reactivate.
        await page.GetByTestId("site-deactivate").ClickAsync();
        await Expect(page.GetByTestId("site-inactive")).ToBeVisibleAsync();
        Assert.Contains(session.Dialogs, d => d.StartsWith($"Deactivate {renamed}?", StringComparison.Ordinal));
        await page.GetByTestId("site-reactivate").ClickAsync();
        await Expect(page.GetByTestId("site-inactive")).ToHaveCountAsync(0);

        await using (var scope = app.CreateDbScope(out var db))
        {
            var site = await db.Sites.AsNoTracking().SingleAsync(s => s.Name == renamed);
            Assert.True(site.IsActive);
            Assert.Equal("E" + suffix[..6], site.Code);
            Assert.True(await db.Buildings.AnyAsync(b => b.SiteId == site.Id && b.Name == "North Wing"));
        }

        session.AssertNoConsoleErrors();
    }
}
