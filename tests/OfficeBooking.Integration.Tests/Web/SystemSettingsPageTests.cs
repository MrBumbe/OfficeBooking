using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Admin.Settings;
using OfficeBooking.Domain.Settings;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>System settings page (T20): Global Admin only (allowed + forbidden), validation, concurrency, audit, manual cleanup.</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public partial class SystemSettingsPageTests(PostgresWebApplicationFactory factory)
{
    private const string Page = "/Admin/Settings";
    private const string User = "DOMAIN\\test.user1";
    private const string SiteAdminAlpha = "DOMAIN\\test.siteadmin.alpha";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    [Theory]
    [InlineData(User)]
    [InlineData(SiteAdminAlpha)]
    public async Task Page_IsForbiddenForNonGlobalAdmins_GetSaveAndRunCleanup(string username)
    {
        using var client = new PageClient(factory, username);
        // Any page with a form: authorization answers 403 before the antiforgery token is checked. (/Profile has a form
        // only when the user may book on some site, which depends on what other tests arranged.)
        using var admin = new PageClient(factory, GlobalAdmin);
        var tokenSource = await admin.GetPageAsync(Page);
        var before = await StoredAsync();

        var (getStatus, _) = await client.GetAsync(Page);
        var save = await client.PostAsync(Page, tokenSource, [.. Fields(logs: "5"), ("VersionStamp", "-.-.-.-")]);
        var run = await client.PostAsync(Page + "?handler=RunCleanup", tokenSource);

        Assert.Equal(HttpStatusCode.Forbidden, getStatus);
        Assert.Equal(HttpStatusCode.Forbidden, save.Status);
        Assert.Equal(HttpStatusCode.Forbidden, run.Status);
        Assert.Equal(before, await StoredAsync());
    }

    [Fact]
    public async Task GlobalAdmin_SeesCurrentValuesAndDefaults()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync(Page);

        Assert.Contains("data-testid=\"settings-form\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"Input.GuestDataRetentionDays\"", html, StringComparison.Ordinal);
        Assert.Contains("Default 730 days.", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"run-cleanup\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GlobalAdmin_Saves_StoredAuditedAndShownAsChanged()
    {
        var original = await StoredAsync();
        using var client = new PageClient(factory, GlobalAdmin);
        try
        {
            var form = await client.GetPageAsync(Page);

            var post = await client.PostAsync(Page, form, [.. Fields(logs: "45", guests: "30"), ("VersionStamp", StampIn(form))]);

            Assert.Equal(HttpStatusCode.Redirect, post.Status);
            Assert.Equal(Page, post.Location);
            var stored = await StoredAsync();
            Assert.Equal("45", stored[SystemSettingKeys.LogRetentionDays.Key]);
            Assert.Equal("30", stored[SystemSettingKeys.GuestDataRetentionDays.Key]);
            if (!original.ContainsKey(SystemSettingKeys.LogFileRetentionDays.Key))
            {
                // Posted unchanged at its default → no row is created.
                Assert.False(stored.ContainsKey(SystemSettingKeys.LogFileRetentionDays.Key));
            }

            var (scope, db) = factory.CreateDbContext();
            await using (scope)
            {
                var audit = await db.AuditEntries.AsNoTracking()
                    .Where(a => a.EntityType == nameof(AppSetting) && a.EntityId == SystemSettingKeys.GuestDataRetentionDays.Key)
                    .OrderByDescending(a => a.Id)
                    .FirstAsync();
                Assert.Equal(GlobalAdmin, audit.Username);
                Assert.Contains("30", audit.NewValues, StringComparison.Ordinal);
            }

            var after = await client.GetPageAsync(Page);
            var meta = Regex.Match(after, "data-testid=\"setting-meta-GuestDataRetentionDays\">(?<m>.*?)</span>", RegexOptions.Singleline).Groups["m"].Value;
            Assert.Contains("Changed ", meta, StringComparison.Ordinal);
            Assert.Contains("UTC by ", meta, StringComparison.Ordinal);
            Assert.Contains("test.globaladmin", meta, StringComparison.Ordinal);
        }
        finally
        {
            await RestoreAsync(original);
        }
    }

    [Theory]
    [InlineData("0", "90", "730", "90")]
    [InlineData("90", "90", "29", "90")]
    [InlineData("90", "90", "730", "3651")]
    [InlineData("", "90", "730", "90")]
    public async Task InvalidValues_AreRejected_NothingStored(string logs, string files, string audit, string guests)
    {
        var before = await StoredAsync();
        using var client = new PageClient(factory, GlobalAdmin);
        var form = await client.GetPageAsync(Page);

        var post = await client.PostAsync(Page, form, [.. Fields(logs, files, audit, guests), ("VersionStamp", StampIn(form))]);

        Assert.Equal(HttpStatusCode.OK, post.Status);
        Assert.Contains("invalid-feedback", post.Html, StringComparison.Ordinal);
        Assert.Matches("field-validation-error[^>]*>[^<]+<", post.Html);
        Assert.Equal(before, await StoredAsync());
    }

    [Fact]
    public async Task StaleForm_IsAConflict_NothingStored()
    {
        var original = await StoredAsync();
        using var client = new PageClient(factory, GlobalAdmin);
        try
        {
            var stale = await client.GetPageAsync(Page);
            var fresh = await client.GetPageAsync(Page);
            var first = await client.PostAsync(Page, fresh, [.. Fields(logs: "60"), ("VersionStamp", StampIn(fresh))]);
            Assert.Equal(HttpStatusCode.Redirect, first.Status);

            var second = await client.PostAsync(Page, stale, [.. Fields(logs: "70"), ("VersionStamp", StampIn(stale))]);

            Assert.Equal(HttpStatusCode.OK, second.Status);
            Assert.Contains("data-testid=\"reload\"", second.Html, StringComparison.Ordinal);
            Assert.Equal("60", (await StoredAsync())[SystemSettingKeys.LogRetentionDays.Key]);
        }
        finally
        {
            await RestoreAsync(original);
        }
    }

    [Fact]
    public async Task GlobalAdmin_RunsCleanupNow_RedirectsWithResult()
    {
        using var client = new PageClient(factory, GlobalAdmin);
        var form = await client.GetPageAsync(Page);

        var run = await client.PostAsync(Page + "?handler=RunCleanup", form);

        Assert.Equal(HttpStatusCode.Redirect, run.Status);
        Assert.Equal(Page, run.Location);
        var page = await client.GetPageAsync(Page);
        Assert.Contains("Cleanup finished", page, StringComparison.Ordinal);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static (string Key, string Value)[] Fields(
        string logs = "90", string files = "31", string audit = "730", string guests = "90") =>
    [
        ("Input.LogRetentionDays", logs),
        ("Input.LogFileRetentionDays", files),
        ("Input.AuditRetentionDays", audit),
        ("Input.GuestDataRetentionDays", guests),
    ];

    private static string StampIn(string html)
    {
        var value = StampField().Match(html).Groups["v"].Value;
        Assert.False(string.IsNullOrEmpty(value), "VersionStamp field missing");
        return value;
    }

    [Fact]
    public async Task EmailCard_ShowsTheMissingSmtpSettings_AndTheTestReportsThem()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync(Page);
        var sent = await client.PostAsync(Page + "?handler=TestEmail", html);
        var after = await client.GetPageAsync(Page);

        // The Testing environment has no SMTP server: the card says so and the button is disabled.
        Assert.Contains("data-testid=\"email-card\"", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"email-problems\"", html, StringComparison.Ordinal);
        Assert.Contains("Smtp:Host", html, StringComparison.Ordinal);
        Assert.Matches("data-testid=\"send-test-email\" disabled", html);
        Assert.Equal(HttpStatusCode.Redirect, sent.Status);
        Assert.Contains("SMTP is not configured", after, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(User)]
    [InlineData(SiteAdminAlpha)]
    public async Task TestEmail_IsForbiddenForNonGlobalAdmins(string username)
    {
        using var client = new PageClient(factory, username);
        using var admin = new PageClient(factory, GlobalAdmin);
        var tokenSource = await admin.GetPageAsync(Page); // 403 comes before the antiforgery check

        var result = await client.PostAsync(Page + "?handler=TestEmail", tokenSource);

        Assert.Equal(HttpStatusCode.Forbidden, result.Status);
    }

    /// <summary>Stored rows of the editable settings (key → value).</summary>
    private async Task<Dictionary<string, string>> StoredAsync()
    {
        var keys = SystemSettingKeys.All.Select(d => AppSetting.NormalizeKey(d.Key)).ToList();
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            return await db.AppSettings.AsNoTracking()
                .Where(s => keys.Contains(s.NormalizedKey))
                .ToDictionaryAsync(s => s.Key, s => s.Value);
        }
    }

    /// <summary>Puts the stored rows back the way they were (rows created by the test are removed).</summary>
    private async Task RestoreAsync(Dictionary<string, string> original)
    {
        var keys = SystemSettingKeys.All.Select(d => AppSetting.NormalizeKey(d.Key)).ToList();
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            foreach (var row in await db.AppSettings.Where(s => keys.Contains(s.NormalizedKey)).ToListAsync())
            {
                if (original.TryGetValue(row.Key, out var value))
                {
                    row.SetValue(value, DateTimeOffset.UtcNow, null);
                }
                else
                {
                    db.AppSettings.Remove(row);
                }
            }

            await db.SaveChangesAsync();
        }
    }

    [GeneratedRegex("""name="VersionStamp" value="(?<v>[^"]*)""")]
    private static partial Regex StampField();
}
