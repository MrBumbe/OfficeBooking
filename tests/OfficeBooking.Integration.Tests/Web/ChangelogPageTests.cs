using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Changelog page (T37, ADR-072): every signed-in user may read it (allowed), anonymous visitors may not (forbidden);
/// the footer version links to it; the content is the CHANGELOG.md embedded in this build.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ChangelogPageTests(PostgresWebApplicationFactory factory)
{
    private const string Page = "/Changelog";

    [Theory]
    [InlineData("DOMAIN\\test.user1")]
    [InlineData("DOMAIN\\test.siteadmin.alpha")]
    [InlineData("DOMAIN\\test.globaladmin")]
    public async Task SignedInUsers_SeeTheReleaseHistory(string username)
    {
        using var client = new PageClient(factory, username);

        var (status, html) = await client.GetAsync(Page);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<h1>Changelog</h1>", html, StringComparison.Ordinal);
        Assert.Contains($"data-testid=\"changelog-running-version\">{AppInfo.Version}<", html, StringComparison.Ordinal);
        Assert.Contains("data-version=\"1.0.0\"", html, StringComparison.Ordinal);
        Assert.Contains("<time datetime=\"2026-12-03\">3 December 2026</time>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DevBuild_ShowsUnreleasedChanges()
    {
        // Test builds are 0.0.0-dev – not a stable release, so [Unreleased] is part of what this build contains.
        Assert.False(OfficeBooking.Application.Common.Changelog.ChangelogDocument.IsStable(AppInfo.Version));
        using var client = new PageClient(factory, "DOMAIN\\test.user1");

        var (_, html) = await client.GetAsync(Page);

        Assert.Contains("data-version=\"unreleased\"", html, StringComparison.Ordinal);
        Assert.Contains("In this build", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Anonymous_IsRefused()
    {
        using var anonymous = factory.WithWebHostBuilder(b => b.UseSetting("DevImpersonation:DefaultUser", "")).CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost/") });

        using var response = await anonymous.GetAsync(new Uri(Page, UriKind.Relative));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain("changelog-release", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FooterVersion_LinksToTheChangelog()
    {
        using var client = new PageClient(factory, "DOMAIN\\test.user1");

        var (_, html) = await client.GetAsync("/MyBookings");

        Assert.Matches("<a class=\"ob-footer-version\" href=\"/Changelog\"[^>]*data-testid=\"footer-version\"", html);
    }
}
