using Microsoft.Playwright;

namespace OfficeBooking.E2E.Tests.Fixtures;

/// <summary>
/// Browser settings, overridable with environment variables:
/// <list type="bullet">
/// <item><c>E2E_BROWSER_CHANNEL</c> – <c>msedge</c> (default on Windows: the installed Edge, no download), <c>chrome</c>, or
/// <c>chromium</c> (default elsewhere: Playwright's own build, install it once with <c>playwright.ps1 install chromium</c>).</item>
/// <item><c>E2E_HEADED=1</c> – show the browser; <c>E2E_SLOWMO=250</c> – slow every action down (ms).</item>
/// </list>
/// </summary>
public static class E2ESettings
{
    public static readonly ViewportSize Desktop = new() { Width = 1440, Height = 900 };

    public static readonly ViewportSize Mobile = new() { Width = 390, Height = 844 };

    public const float TimeoutMs = 15_000;

    public static BrowserTypeLaunchOptions LaunchOptions()
    {
        var channel = Environment.GetEnvironmentVariable("E2E_BROWSER_CHANNEL");
        if (string.IsNullOrWhiteSpace(channel))
        {
            channel = OperatingSystem.IsWindows() ? "msedge" : "chromium";
        }

        _ = float.TryParse(Environment.GetEnvironmentVariable("E2E_SLOWMO"), System.Globalization.CultureInfo.InvariantCulture, out var slowMo);
        return new BrowserTypeLaunchOptions
        {
            Channel = channel == "chromium" ? null : channel,
            Headless = Environment.GetEnvironmentVariable("E2E_HEADED") != "1",
            SlowMo = slowMo,
        };
    }
}
