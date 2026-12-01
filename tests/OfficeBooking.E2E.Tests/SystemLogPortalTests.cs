using System.Text.RegularExpressions;
using OfficeBooking.E2E.Tests.Fixtures;
using static Microsoft.Playwright.Assertions;

namespace OfficeBooking.E2E.Tests;

/// <summary>
/// Logs portal: an unhandled error shows a friendly page with a reference; a global admin finds the entry by that
/// reference in System logs and opens the exception details.
/// </summary>
[Collection(E2ECollection.Name)]
[Trait("Category", "E2E")]
public partial class SystemLogPortalTests(E2EAppFactory app)
{
    [Fact]
    public async Task GlobalAdmin_FindsAnErrorByItsReference_AndSeesTheException()
    {
        await using var session = await app.NewSessionAsync(Users.GlobalAdmin);
        var page = session.Page;

        // Forced unhandled exception (Development/Testing only): friendly page, no exception text, a reference.
        Assert.Equal(500, await session.GotoAsync("/Dev/Throw"));
        var reference = (await page.GetByTestId("correlation-id").TextContentAsync())!.Trim();
        Assert.Matches(ReferencePattern(), reference);
        await Expect(page.Locator("body")).Not.ToContainTextAsync("Forced test exception");

        // Search by the reference (the database sink writes in batches – reload until the entry is there).
        Assert.Equal(200, await session.GotoAsync("/Admin/Logs"));
        await page.Locator("#cid").FillAsync(reference);
        await page.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Filter" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("cid=", RegexOptions.None, TimeSpan.FromSeconds(1)));
        var errorRow = page.GetByTestId("log-row").Filter(new() { HasText = "Unhandled exception while processing GET /Dev/Throw" });
        for (var attempt = 0; attempt < 50 && await errorRow.CountAsync() == 0; attempt++)
        {
            await Task.Delay(200);
            await page.ReloadAsync();
        }

        await Expect(errorRow).ToHaveCountAsync(1);
        await errorRow.GetByTestId("log-link").ClickAsync();

        await Expect(page.GetByTestId("log-level")).ToHaveTextAsync("Error");
        await Expect(page.GetByTestId("log-exception")).ToContainTextAsync("Forced test exception (Dev/Throw)");
        await Expect(page.GetByTestId("log-stacktrace")).ToContainTextAsync("ThrowForcedException");
        await Expect(page.GetByTestId("correlation-link")).ToHaveTextAsync(reference);
        session.AssertNoConsoleErrors(500);
    }

    [GeneratedRegex("^[A-Za-z0-9:.\\-|]+$", RegexOptions.None, 1000)]
    private static partial Regex ReferencePattern();
}
