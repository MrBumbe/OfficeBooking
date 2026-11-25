using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Fixtures;

/// <summary>
/// Razor Pages test client: signed in as a seeded/test user via the impersonation header, no automatic redirects
/// (tests assert the PRG redirect), and helpers to post forms with the antiforgery token of a rendered page.
/// </summary>
internal sealed partial class PageClient : IDisposable
{
    private readonly HttpClient _client;

    public PageClient(PostgresWebApplicationFactory factory, string username)
    {
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        _client.DefaultRequestHeaders.Add(DevImpersonationDefaults.HeaderName, username);
    }

    public async Task<(HttpStatusCode Status, string Html)> GetAsync(string path)
    {
        using var response = await _client.GetAsync(new Uri(path, UriKind.Relative));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>GET that must answer 200; returns the HTML.</summary>
    public async Task<string> GetPageAsync(string path)
    {
        var (status, html) = await GetAsync(path);
        Assert.True(status == HttpStatusCode.OK, $"GET {path}: expected 200, got {(int)status}");
        return html;
    }

    /// <summary>Posts <paramref name="fields"/> with the antiforgery token found in <paramref name="tokenSourceHtml"/>.</summary>
    public async Task<PostResult> PostAsync(string path, string tokenSourceHtml, params (string Key, string Value)[] fields)
    {
        var token = AntiforgeryToken().Match(tokenSourceHtml).Groups["token"].Value;
        Assert.False(string.IsNullOrEmpty(token), "antiforgery token missing in the source page");

        var values = fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)).ToList();
        values.Add(new("__RequestVerificationToken", token));
        using var content = new FormUrlEncodedContent(values);
        using var response = await _client.PostAsync(new Uri(path, UriKind.Relative), content);
        return new PostResult(response.StatusCode, response.Headers.Location?.OriginalString, await response.Content.ReadAsStringAsync());
    }

    public void Dispose() => _client.Dispose();

    /// <summary>Value of the hidden <c>RowVersion</c> field of an edit form.</summary>
    public static string RowVersionIn(string html)
    {
        var value = RowVersionField().Match(html).Groups["v"].Value;
        Assert.False(string.IsNullOrEmpty(value), "RowVersion field missing");
        return value;
    }

    [GeneratedRegex("""name="__RequestVerificationToken" type="hidden" value="(?<token>[^"]+)""")]
    private static partial Regex AntiforgeryToken();

    [GeneratedRegex("""name="RowVersion" value="(?<v>[^"]*)""")]
    private static partial Regex RowVersionField();
}

/// <summary>Response of a form post: status, redirect target (PRG) and body.</summary>
internal sealed record PostResult(HttpStatusCode Status, string? Location, string Html);
