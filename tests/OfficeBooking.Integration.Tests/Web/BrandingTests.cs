using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Common.Branding;
using OfficeBooking.Domain.Settings;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Branding (T31, ADR-061): Global Admin sets the app name and logo on System settings (allowed + forbidden), the name is
/// used in the header, title and footer, the logo is served by the anonymous image endpoint, changes are audited.
/// Every test puts the branding back as it was – the header is shared by all pages.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public partial class BrandingTests(PostgresWebApplicationFactory factory)
{
    private const string Page = "/Admin/Settings";
    private const string User = "DOMAIN\\test.user1";
    private const string SiteAdminAlpha = "DOMAIN\\test.siteadmin.alpha";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    [Theory]
    [InlineData(User)]
    [InlineData(SiteAdminAlpha)]
    public async Task SaveAndRemoveLogo_AreForbiddenForNonGlobalAdmins(string username)
    {
        await ResetAsync();
        using var client = new PageClient(factory, username);
        // Any page with a form: authorization answers 403 before the antiforgery token is checked. (/Profile has a form
        // only when the user may book on some site, which depends on what other tests arranged.)
        using var admin = new PageClient(factory, GlobalAdmin);
        var tokenSource = await admin.GetPageAsync(Page);

        var save = await client.PostMultipartAsync(Page + "?handler=Branding", tokenSource,
            [("Brand.Name", "Hijacked"), ("Brand.ShowNameWithLogo", "true"), ("BrandingVersionStamp", "-.-.-.-")],
            ("logo", "logo.png", TestImages.Png(120, 40), "image/png"));
        var remove = await client.PostAsync(Page + "?handler=RemoveLogo", tokenSource, ("BrandingVersionStamp", "-.-.-.-"));

        Assert.Equal(HttpStatusCode.Forbidden, save.Status);
        Assert.Equal(HttpStatusCode.Forbidden, remove.Status);
        Assert.Empty(await StoredAsync());
        Assert.False(await HasLogoAsync());
    }

    [Fact]
    public async Task Default_ShowsOfficeBooking_WithTheDefaultMark()
    {
        await ResetAsync();
        using var client = new PageClient(factory, User);

        var html = await client.GetPageAsync("/MyBookings");

        Assert.Contains("<title>My bookings · OfficeBooking</title>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains("class=\"ob-brand-mark\"", html, StringComparison.Ordinal);
        Assert.Matches("data-testid=\"brand-name\">OfficeBooking<", html);
        Assert.DoesNotContain("data-testid=\"brand-logo\"", html, StringComparison.Ordinal);
        var (status, _, _) = await client.GetRawAsync("/branding/logo");
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Fact]
    public async Task GlobalAdmin_SetsNameAndLogo_UsedEverywhere_AndAudited()
    {
        await ResetAsync();
        try
        {
            using var admin = new PageClient(factory, GlobalAdmin);
            var form = await admin.GetPageAsync(Page);
            var png = TestImages.Png(300, 80, 20, 90, 200);

            var post = await admin.PostMultipartAsync(Page + "?handler=Branding", form,
                [("Brand.Name", "  Acme   Desks  "), ("Brand.ShowNameWithLogo", "true"), ("BrandingVersionStamp", StampIn(form))],
                ("logo", "C:\\fakepath\\acme-logo.png", png, "image/png"));

            Assert.Equal(HttpStatusCode.Redirect, post.Status);
            Assert.Equal(Page, post.Location);
            var stored = await StoredAsync();
            Assert.Equal("Acme Desks", stored[BrandingSettingKeys.Name]);
            Assert.False(stored.ContainsKey(BrandingSettingKeys.ShowNameWithLogo)); // default, not stored
            Assert.Contains("image/png, 300×80 px", stored[BrandingSettingKeys.Logo], StringComparison.Ordinal);
            Assert.EndsWith(", acme-logo.png", stored[BrandingSettingKeys.Logo], StringComparison.Ordinal);

            // Every page: header, title and footer (another user sees it at once – the cache was cleared).
            using var user = new PageClient(factory, User);
            var html = await user.GetPageAsync("/MyBookings");
            Assert.Contains("<title>My bookings · Acme Desks</title>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
            Assert.Matches("data-testid=\"brand-name\">Acme Desks<", html);
            Assert.Matches("data-testid=\"footer-name\">&copy; \\d{4} Acme Desks<", html);
            Assert.Contains($"OfficeBooking {OfficeBooking.Web.Ui.AppInfo.Version}", html, StringComparison.Ordinal);
            var src = LogoSrc().Match(html);
            Assert.True(src.Success, "logo img missing");
            Assert.Contains("width=\"300\" height=\"80\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain("class=\"ob-brand-mark\"", Header(html), StringComparison.Ordinal);

            // The endpoint serves the bytes with the detected type, cached for a year with the current version.
            var (status, body, response) = await user.GetRawAsync(WebUtility.HtmlDecode(src.Groups["src"].Value));
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal(png, body);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", string.Join(",", response.Headers.GetValues("X-Content-Type-Options")));
            Assert.Contains("max-age=31536000", response.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
            var (_, _, stale) = await user.GetRawAsync("/branding/logo?v=old");
            Assert.True(stale.Headers.CacheControl?.NoCache);

            var (scope, db) = factory.CreateDbContext();
            await using (scope)
            {
                var audited = await db.AuditEntries.AsNoTracking()
                    .Where(a => a.EntityType == nameof(AppSetting) && (a.EntityId == BrandingSettingKeys.Name || a.EntityId == BrandingSettingKeys.Logo))
                    .ToListAsync();
                Assert.Contains(audited, a => a.EntityId == BrandingSettingKeys.Name && a.Username == GlobalAdmin);
                Assert.Contains(audited, a => a.EntityId == BrandingSettingKeys.Logo && a.Username == GlobalAdmin);
            }

            // Logo only: the name is hidden in the header (but still the logo's alt text, title and footer).
            var form2 = await admin.GetPageAsync(Page);
            Assert.Contains("data-testid=\"brand-logo-meta\"", form2, StringComparison.Ordinal);
            var hide = await admin.PostMultipartAsync(Page + "?handler=Branding", form2,
                [("Brand.Name", "Acme Desks"), ("Brand.ShowNameWithLogo", "false"), ("BrandingVersionStamp", StampIn(form2))]);
            Assert.Equal(HttpStatusCode.Redirect, hide.Status);
            var logoOnly = Header(await user.GetPageAsync("/MyBookings"));
            Assert.Contains("alt=\"Acme Desks\"", logoOnly, StringComparison.Ordinal);
            Assert.Contains("ob-brand-name d-none", logoOnly, StringComparison.Ordinal);

            // Remove the logo: default mark again, the name is shown again, the description row is deleted (audited).
            var form3 = await admin.GetPageAsync(Page);
            var remove = await admin.PostAsync(Page + "?handler=RemoveLogo", form3, ("BrandingVersionStamp", StampIn(form3)));
            Assert.Equal(HttpStatusCode.Redirect, remove.Status);
            Assert.False(await HasLogoAsync());
            Assert.False((await StoredAsync()).ContainsKey(BrandingSettingKeys.Logo));
            var removed = Header(await user.GetPageAsync("/MyBookings"));
            Assert.Contains("class=\"ob-brand-mark\"", removed, StringComparison.Ordinal);
            Assert.Matches("class=\"ob-brand-name\" data-testid=\"brand-name\">Acme Desks<", removed);
            Assert.Equal(HttpStatusCode.NotFound, (await user.GetRawAsync("/branding/logo")).Status);
        }
        finally
        {
            await ResetAsync();
        }
    }

    [Fact]
    public async Task LogoEndpoint_IsAnonymous()
    {
        await ResetAsync();
        try
        {
            await ArrangeLogoAsync(TestImages.Png(64, 64));
            using var anonymous = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri("https://localhost/"),
            });

            using var response = await anonymous.GetAsync(new Uri("/branding/logo", UriKind.Relative));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        }
        finally
        {
            await ResetAsync();
        }
    }

    [Theory]
    [InlineData("1234567890123456789012345678901", "at most 30 characters")]
    [InlineData("Tab\u0001Name", "control characters")]
    public async Task InvalidName_IsRejected_NothingStored(string name, string message)
    {
        await ResetAsync();
        using var admin = new PageClient(factory, GlobalAdmin);
        var form = await admin.GetPageAsync(Page);

        var post = await admin.PostMultipartAsync(Page + "?handler=Branding", form,
            [("Brand.Name", name), ("Brand.ShowNameWithLogo", "true"), ("BrandingVersionStamp", StampIn(form))]);

        Assert.Equal(HttpStatusCode.OK, post.Status);
        Assert.Contains(message, post.Html, StringComparison.Ordinal);
        // The retention form is still filled from the database.
        Assert.Matches("name=\"Input.AuditRetentionDays\"[^>]*value=\"\\d+\"", post.Html);
        Assert.Empty(await StoredAsync());
    }

    [Fact]
    public async Task ThirtyCharacterName_IsAccepted()
    {
        await ResetAsync();
        try
        {
            using var admin = new PageClient(factory, GlobalAdmin);
            var form = await admin.GetPageAsync(Page);

            var post = await admin.PostMultipartAsync(Page + "?handler=Branding", form,
                [("Brand.Name", new string('x', 30)), ("Brand.ShowNameWithLogo", "true"), ("BrandingVersionStamp", StampIn(form))]);

            Assert.Equal(HttpStatusCode.Redirect, post.Status);
            Assert.Equal(new string('x', 30), (await StoredAsync())[BrandingSettingKeys.Name]);
            var page = await admin.GetPageAsync(Page);
            Assert.Contains("maxlength=\"30\"", page, StringComparison.Ordinal);
            Assert.Contains("data-testid=\"brand-name-count\">30 / 30<", page, StringComparison.Ordinal);
        }
        finally
        {
            await ResetAsync();
        }
    }

    [Theory]
    [InlineData("logo.svg", "image/svg+xml", "SVG images are not supported")]
    [InlineData("logo.png", "image/png", "not a PNG, JPEG or WebP")]
    [InlineData("tiny.png", "image/png", "between 16 and 4000 pixels")]
    [InlineData("huge.png", "image/png", "too large")]
    public async Task InvalidLogo_IsRejected_NothingStored(string fileName, string contentType, string message)
    {
        await ResetAsync();
        var content = fileName switch
        {
            "logo.svg" => Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"),
            "tiny.png" => TestImages.Png(10, 10),
            "huge.png" => [.. TestImages.Png(20, 20), .. new byte[BrandLogo.MaxBytes]],
            _ => Encoding.UTF8.GetBytes("not an image at all, just text"),
        };
        using var admin = new PageClient(factory, GlobalAdmin);
        var form = await admin.GetPageAsync(Page);

        var post = await admin.PostMultipartAsync(Page + "?handler=Branding", form,
            [("Brand.Name", "Acme"), ("Brand.ShowNameWithLogo", "true"), ("BrandingVersionStamp", StampIn(form))],
            ("logo", fileName, content, contentType));

        Assert.Equal(HttpStatusCode.OK, post.Status);
        Assert.Contains(message, post.Html, StringComparison.Ordinal);
        Assert.Empty(await StoredAsync()); // the name is not saved either (all or nothing)
        Assert.False(await HasLogoAsync());
    }

    [Fact]
    public async Task StaleForm_IsAConflict_NothingStored()
    {
        await ResetAsync();
        try
        {
            using var admin = new PageClient(factory, GlobalAdmin);
            var stale = await admin.GetPageAsync(Page);
            var fresh = await admin.GetPageAsync(Page);
            var first = await admin.PostMultipartAsync(Page + "?handler=Branding", fresh,
                [("Brand.Name", "First"), ("Brand.ShowNameWithLogo", "true"), ("BrandingVersionStamp", StampIn(fresh))]);
            Assert.Equal(HttpStatusCode.Redirect, first.Status);

            var second = await admin.PostMultipartAsync(Page + "?handler=Branding", stale,
                [("Brand.Name", "Second"), ("Brand.ShowNameWithLogo", "true"), ("BrandingVersionStamp", StampIn(stale))]);

            Assert.Equal(HttpStatusCode.OK, second.Status);
            Assert.Contains("data-testid=\"branding-reload\"", second.Html, StringComparison.Ordinal);
            Assert.Equal("First", (await StoredAsync())[BrandingSettingKeys.Name]);
        }
        finally
        {
            await ResetAsync();
        }
    }

    [Fact]
    public async Task EmptyName_MeansTheDefault()
    {
        await ResetAsync();
        try
        {
            using var admin = new PageClient(factory, GlobalAdmin);
            var form = await admin.GetPageAsync(Page);
            await admin.PostMultipartAsync(Page + "?handler=Branding", form,
                [("Brand.Name", "Acme"), ("Brand.ShowNameWithLogo", "true"), ("BrandingVersionStamp", StampIn(form))]);
            var form2 = await admin.GetPageAsync(Page);

            var post = await admin.PostMultipartAsync(Page + "?handler=Branding", form2,
                [("Brand.Name", "   "), ("Brand.ShowNameWithLogo", "true"), ("BrandingVersionStamp", StampIn(form2))]);

            Assert.Equal(HttpStatusCode.Redirect, post.Status);
            Assert.Equal(string.Empty, (await StoredAsync())[BrandingSettingKeys.Name]);
            Assert.Contains("<title>System settings · OfficeBooking</title>", WebUtility.HtmlDecode(await admin.GetPageAsync(Page)), StringComparison.Ordinal);
        }
        finally
        {
            await ResetAsync();
        }
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static string Header(string html)
    {
        var start = html.IndexOf("<header", StringComparison.Ordinal);
        var end = html.IndexOf("</header>", StringComparison.Ordinal);
        return html[start..end];
    }

    private static string StampIn(string html)
    {
        var match = StampField().Match(html);
        Assert.True(match.Success, "BrandingVersionStamp field missing");
        return match.Groups["v"].Value;
    }

    private async Task<Dictionary<string, string>> StoredAsync()
    {
        var keys = BrandingSettingKeys.All.Select(AppSetting.NormalizeKey).ToList();
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            return await db.AppSettings.AsNoTracking()
                .Where(s => keys.Contains(s.NormalizedKey))
                .ToDictionaryAsync(s => s.Key, s => s.Value);
        }
    }

    private async Task<bool> HasLogoAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            return await db.BrandLogos.AnyAsync();
        }
    }

    private async Task ArrangeLogoAsync(byte[] png)
    {
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(png));
            db.BrandLogos.Add(BrandLogo.Create(new BrandLogoImage(BrandLogoImage.Png, 64, 64, sha), png, DateTimeOffset.UtcNow, null));
            await db.SaveChangesAsync();
        }

        factory.Services.GetRequiredService<IBrandingProvider>().Invalidate();
    }

    /// <summary>No branding rows, no logo – the defaults apply.</summary>
    private async Task ResetAsync()
    {
        var keys = BrandingSettingKeys.All.Select(AppSetting.NormalizeKey).ToList();
        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            db.AppSettings.RemoveRange(await db.AppSettings.Where(s => keys.Contains(s.NormalizedKey)).ToListAsync());
            db.BrandLogos.RemoveRange(await db.BrandLogos.ToListAsync());
            await db.SaveChangesAsync();
        }

        factory.Services.GetRequiredService<IBrandingProvider>().Invalidate();
    }

    [GeneratedRegex("""name="BrandingVersionStamp" value="(?<v>[^"]*)""")]
    private static partial Regex StampField();

    [GeneratedRegex("""<img class="ob-brand-logo" src="(?<src>[^"]+)""")]
    private static partial Regex LogoSrc();
}
