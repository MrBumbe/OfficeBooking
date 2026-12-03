using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Admin.Updates;
using OfficeBooking.Domain.Settings;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// The Global Admin switch for automatic updates on System settings (T35f, ADR-065): Global Admins only (allowed +
/// forbidden), stored + audited, can pause but not allow more than the server's policy, stale form = conflict.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public sealed partial class AutomaticUpdateSwitchPageTests(PostgresWebApplicationFactory factory) : IAsyncLifetime
{
    private const string Page = "/Admin/Settings";
    private const string Handler = Page + "?handler=AutomaticUpdates";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    [Theory]
    [InlineData("DOMAIN\\test.user1")]
    [InlineData("DOMAIN\\test.siteadmin.alpha")]
    public async Task NonGlobalAdmins_CannotChangeTheSwitch(string username)
    {
        using var admin = new PageClient(factory, GlobalAdmin);
        var tokenSource = await admin.GetPageAsync(Page);
        using var client = new PageClient(factory, username);

        var post = await client.PostAsync(Handler, tokenSource, ("enabled", "false"), ("SwitchVersionStamp", "-"));

        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.Null(await StoredAsync());
    }

    [Fact]
    public async Task GlobalAdmin_PausesAndAllowsAgain_StoredAndAudited()
    {
        WriteStatus("MinorAndPatch", "03:00");
        using var client = new PageClient(factory, GlobalAdmin);
        var page = await client.GetPageAsync(Page);
        Assert.Contains("data-testid=\"update-pause\"", page, StringComparison.Ordinal);

        var pause = await client.PostAsync(Handler, page, ("enabled", "false"), ("SwitchVersionStamp", StampIn(page)));

        Assert.Equal(HttpStatusCode.Redirect, pause.Status);
        Assert.Equal("false", await StoredAsync());
        var paused = await client.GetPageAsync(Page);
        Assert.Contains("data-testid=\"update-resume\"", paused, StringComparison.Ordinal);
        Assert.Contains("<span class=\"badge text-bg-warning\">Paused</span>", paused, StringComparison.Ordinal);
        Assert.Contains("by a global administrator", paused, StringComparison.Ordinal);
        Assert.Contains("test.globaladmin", Regex.Match(paused, "data-testid=\"update-switch-meta\">(?<m>.*?)</div>", RegexOptions.Singleline).Groups["m"].Value, StringComparison.Ordinal);

        var resume = await client.PostAsync(Handler, paused, ("enabled", "true"), ("SwitchVersionStamp", StampIn(paused)));

        Assert.Equal(HttpStatusCode.Redirect, resume.Status);
        Assert.Equal("true", await StoredAsync());
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var audit = await db.AuditEntries.AsNoTracking()
                .Where(a => a.EntityType == nameof(AppSetting) && a.EntityId == AutomaticUpdateSetting.Key)
                .OrderBy(a => a.Id)
                .ToListAsync();
            Assert.Equal(2, audit.Count);
            Assert.All(audit, a => Assert.Equal(GlobalAdmin, a.Username));
            Assert.Contains("false", audit[0].NewValues, StringComparison.Ordinal);
            Assert.Contains("true", audit[1].NewValues, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("CheckOnly", "03:00")]
    [InlineData("Off", "03:00")]
    [InlineData("MinorAndPatch", null)]
    public async Task ServerForbids_SwitchCannotBeTurnedOn_ButCanBePaused(string policy, string? schedule)
    {
        WriteStatus(policy, schedule);
        using var client = new PageClient(factory, GlobalAdmin);
        var page = await client.GetPageAsync(Page);

        var pause = await client.PostAsync(Handler, page, ("enabled", "false"), ("SwitchVersionStamp", StampIn(page)));
        Assert.Equal(HttpStatusCode.Redirect, pause.Status);
        Assert.Equal("false", await StoredAsync());

        var paused = await client.GetPageAsync(Page);
        Assert.Matches("data-testid=\"update-resume\"[^>]*disabled", paused);
        Assert.Contains("data-testid=\"update-switch-server-off\"", paused, StringComparison.Ordinal);

        var resume = await client.PostAsync(Handler, paused, ("enabled", "true"), ("SwitchVersionStamp", StampIn(paused)));

        Assert.Equal(HttpStatusCode.Redirect, resume.Status);
        Assert.Equal("false", await StoredAsync());
    }

    [Fact]
    public async Task WithoutStatusFile_TheSwitchWorks_AndSaysTheServerSettingIsUnknown()
    {
        using var client = new PageClient(factory, GlobalAdmin);
        var page = await client.GetPageAsync(Page);

        Assert.Contains("The server's own setting is not known here", page, StringComparison.Ordinal);
        var pause = await client.PostAsync(Handler, page, ("enabled", "false"), ("SwitchVersionStamp", StampIn(page)));

        Assert.Equal(HttpStatusCode.Redirect, pause.Status);
        Assert.Equal("false", await StoredAsync());
    }

    [Fact]
    public async Task StaleForm_IsAConflict_NothingChanged()
    {
        using var client = new PageClient(factory, GlobalAdmin);
        var stale = await client.GetPageAsync(Page);
        var first = await client.PostAsync(Handler, stale, ("enabled", "false"), ("SwitchVersionStamp", StampIn(stale)));
        Assert.Equal(HttpStatusCode.Redirect, first.Status);
        var fresh = await client.GetPageAsync(Page);
        var second = await client.PostAsync(Handler, fresh, ("enabled", "true"), ("SwitchVersionStamp", StampIn(fresh)));
        Assert.Equal("true", await StoredAsync());

        var third = await client.PostAsync(Handler, stale, ("enabled", "false"), ("SwitchVersionStamp", StampIn(stale)));

        Assert.Equal(HttpStatusCode.Redirect, second.Status);
        Assert.Equal(HttpStatusCode.Redirect, third.Status);
        Assert.Equal("true", await StoredAsync());
    }

    public Task InitializeAsync() => CleanUpAsync();

    public Task DisposeAsync() => CleanUpAsync();

    private async Task CleanUpAsync()
    {
        if (File.Exists(factory.UpdateStatusFile))
        {
            File.Delete(factory.UpdateStatusFile);
        }

        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            if (await db.AppSettings.FirstOrDefaultAsync(s => s.NormalizedKey == AutomaticUpdateSetting.NormalizedKey) is { } row)
            {
                db.AppSettings.Remove(row);
                await db.SaveChangesAsync();
            }

            db.AuditEntries.RemoveRange(db.AuditEntries.Where(a => a.EntityType == nameof(AppSetting) && a.EntityId == AutomaticUpdateSetting.Key));
            await db.SaveChangesAsync();
        }
    }

    private async Task<string?> StoredAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            return await db.AppSettings.AsNoTracking()
                .Where(s => s.NormalizedKey == AutomaticUpdateSetting.NormalizedKey)
                .Select(s => s.Value)
                .FirstOrDefaultAsync();
        }
    }

    private void WriteStatus(string policy, string? schedule)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(factory.UpdateStatusFile)!);
        File.WriteAllText(factory.UpdateStatusFile, $$"""
            {
                "schemaVersion": 1,
                "written": "{{DateTimeOffset.UtcNow:O}}",
                "installedVersion": "0.0.0-dev",
                "automaticUpdates": "{{policy}}",
                "scheduleTime": {{(schedule is null ? "null" : $"\"{schedule}\"")}},
                "lastRun": null,
                "latestRelease": null,
                "blocked": null
            }
            """);
    }

    private static string StampIn(string html)
    {
        var value = StampField().Match(html).Groups["v"].Value;
        Assert.False(string.IsNullOrEmpty(value), "SwitchVersionStamp field missing");
        return value;
    }

    [GeneratedRegex("name=\"SwitchVersionStamp\" value=\"(?<v>[^\"]*)\"")]
    private static partial Regex StampField();
}
