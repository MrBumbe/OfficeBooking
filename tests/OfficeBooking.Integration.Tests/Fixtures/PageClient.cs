using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Common.Security;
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
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            // HTTPS like production: the antiforgery cookie is Secure (T22) and is not sent back over plain HTTP.
            BaseAddress = new Uri("https://localhost/"),
        });
        _client.DefaultRequestHeaders.Add(DevImpersonationDefaults.HeaderName, username);

        // Tests arrange sites and access grants directly in the database (the admin pages would invalidate the cached
        // access): start every client with fresh access so the new sites are reachable (T17k).
        factory.Services.GetRequiredService<IUserAccessCache>().InvalidateAll();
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

    /// <summary>Like <see cref="PostAsync"/>, but returns the raw response (headers + bytes), e.g. for file downloads.</summary>
    public async Task<(HttpStatusCode Status, byte[] Body, HttpResponseMessage Response)> PostRawAsync(
        string path, string tokenSourceHtml, params (string Key, string Value)[] fields)
    {
        var token = AntiforgeryToken().Match(tokenSourceHtml).Groups["token"].Value;
        Assert.False(string.IsNullOrEmpty(token), "antiforgery token missing in the source page");

        var values = fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)).ToList();
        values.Add(new("__RequestVerificationToken", token));
        using var content = new FormUrlEncodedContent(values);
        var response = await _client.PostAsync(new Uri(path, UriKind.Relative), content);
        return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(), response);
    }

    /// <summary>Posts a multipart form with one file (<paramref name="fileField"/>) and the antiforgery token of <paramref name="tokenSourceHtml"/>.</summary>
    public async Task<PostResult> PostFileAsync(
        string path,
        string tokenSourceHtml,
        string fileField,
        string fileName,
        byte[] content,
        string contentType = "application/octet-stream")
    {
        var token = AntiforgeryToken().Match(tokenSourceHtml).Groups["token"].Value;
        Assert.False(string.IsNullOrEmpty(token), "antiforgery token missing in the source page");

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        form.Add(file, fileField, fileName);
        form.Add(new StringContent(token), "__RequestVerificationToken");
        using var response = await _client.PostAsync(new Uri(path, UriKind.Relative), form);
        return new PostResult(response.StatusCode, response.Headers.Location?.OriginalString, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Posts a multipart form: <paramref name="fields"/>, optionally one file, and the antiforgery token.</summary>
    public async Task<PostResult> PostMultipartAsync(
        string path,
        string tokenSourceHtml,
        IEnumerable<(string Key, string Value)> fields,
        (string Field, string FileName, byte[] Content, string ContentType)? file = null)
    {
        var token = AntiforgeryToken().Match(tokenSourceHtml).Groups["token"].Value;
        Assert.False(string.IsNullOrEmpty(token), "antiforgery token missing in the source page");

        using var form = new MultipartFormDataContent();
        foreach (var (key, value) in fields)
        {
            form.Add(new StringContent(value), key);
        }

        if (file is { } f)
        {
            var part = new ByteArrayContent(f.Content);
            part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(f.ContentType);
            form.Add(part, f.Field, f.FileName);
        }

        form.Add(new StringContent(token), "__RequestVerificationToken");
        using var response = await _client.PostAsync(new Uri(path, UriKind.Relative), form);
        return new PostResult(response.StatusCode, response.Headers.Location?.OriginalString, await response.Content.ReadAsStringAsync());
    }

    /// <summary>GET returning the raw response (headers + bytes), e.g. for images.</summary>
    public async Task<(HttpStatusCode Status, byte[] Body, HttpResponseMessage Response)> GetRawAsync(string path)
    {
        var response = await _client.GetAsync(new Uri(path, UriKind.Relative));
        return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(), response);
    }

    /// <summary>GET that must answer 200 with an extra <c>Cookie</c> header (e.g. a cookie the app wrote on another day).</summary>
    public async Task<string> GetPageWithCookieAsync(string path, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Add("Cookie", cookie);
        using var response = await _client.SendAsync(request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path}: expected 200, got {(int)response.StatusCode}");
        return await response.Content.ReadAsStringAsync();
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
