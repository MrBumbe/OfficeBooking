using Microsoft.Playwright;

namespace OfficeBooking.E2E.Tests.Fixtures;

/// <summary>
/// One signed-in browser context + page. Collects console errors, uncaught page errors and confirm dialogs, so a test
/// can assert that a flow ran without script errors or CSP violations (<see cref="AssertNoConsoleErrors"/>).
/// </summary>
public sealed class BrowserSession : IAsyncDisposable
{
    private readonly List<string> _errors = [];

    private BrowserSession(IBrowserContext context, IPage page)
    {
        Context = context;
        Page = page;
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                lock (_errors)
                {
                    _errors.Add(message.Text);
                }
            }
        };
        // A sub-resource (CSS, script, font, image, fetch) that fails is always a bug – e.g. static files not served.
        page.Response += (_, response) =>
        {
            if (response.Status >= 400 && response.Request.ResourceType != "document")
            {
                lock (_errors)
                {
                    _errors.Add($"Resource {response.Request.ResourceType} {response.Url} returned {response.Status}");
                }
            }
        };
        page.PageError += (_, error) =>
        {
            lock (_errors)
            {
                _errors.Add("Uncaught: " + error);
            }
        };

        // Forms with data-confirm ask with window.confirm (site.js) – accept, like a user clicking OK.
        page.Dialog += async (_, dialog) =>
        {
            Dialogs.Add(dialog.Message);
            await dialog.AcceptAsync();
        };
    }

    public IBrowserContext Context { get; }

    public IPage Page { get; }

    /// <summary>Messages of the confirm/alert dialogs that were accepted.</summary>
    public List<string> Dialogs { get; } = [];

    internal static async Task<BrowserSession> StartAsync(IBrowserContext context) =>
        new(context, await context.NewPageAsync());

    /// <summary>Navigates to an app-relative URL and returns the HTTP status of the document.</summary>
    public async Task<int> GotoAsync(string url)
    {
        var response = await Page.GotoAsync(url);
        return response?.Status ?? 0;
    }

    /// <summary>
    /// Fails when the page logged console errors. An intended error status of the document itself (403/404/500 page)
    /// logs "Failed to load resource … status of N" – pass the expected statuses to ignore exactly those.
    /// </summary>
    public void AssertNoConsoleErrors(params int[] expectedStatuses)
    {
        string[] unexpected;
        lock (_errors)
        {
            unexpected = _errors
                .Where(e => !expectedStatuses.Any(s => e.Contains($"status of {s}", StringComparison.Ordinal)))
                .ToArray();
        }

        Assert.True(unexpected.Length == 0, "Browser console errors:\n" + string.Join("\n", unexpected));
    }

    public async ValueTask DisposeAsync() => await Context.DisposeAsync();
}
