using System.Net;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin.Updates;
using OfficeBooking.Infrastructure.Updates;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>
/// Version and updater status on System settings (T35e): Global Admins only, every state of the status file the server
/// updater writes, and its content shown encoded.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public sealed class UpdateStatusPageTests(PostgresWebApplicationFactory factory) : IDisposable
{
    private const string Page = "/Admin/Settings";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    /// <summary>As Update-OfficeBooking.ps1 writes it (ConvertTo-Json of New-StatusRecord).</summary>
    private const string RolledBackStatus = """
        {
            "schemaVersion":  1,
            "written":  "2025-11-20T03:05:00.0000000Z",
            "installedVersion":  "0.0.0-dev",
            "automaticUpdates":  "PatchOnly",
            "scheduleTime":  "04:15",
            "lastRun":  {
                "time":  "2026-12-03T03:00:00.0000000Z",
                "result":  "RolledBack",
                "from":  "0.0.0-dev",
                "target":  "9.1.0",
                "message":  "Health check returned 500 <script>alert(1)</script>",
                "log":  "C:\\inetpub\\OfficeBooking\\updater\\logs\\update-20261203-030000.log"
            },
            "latestRelease":  {
                "version":  "9.1.0",
                "checkedAt":  "2026-12-03T03:00:00.0000000Z",
                "url":  "https://github.com/owner/repo/releases/tag/v9.1.0"
            },
            "blocked":  {
                "target":  "9.1.0",
                "result":  "RolledBack"
            }
        }
        """;

    [Theory]
    [InlineData("DOMAIN\\test.user1")]
    [InlineData("DOMAIN\\test.siteadmin.alpha")]
    public async Task NonGlobalAdmins_AreForbidden(string username)
    {
        WriteStatus(RolledBackStatus);
        using var client = new PageClient(factory, username);

        var (status, html) = await client.GetAsync(Page);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.DoesNotContain("update-card", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GlobalAdmin_WithoutStatusFile_SeesVersionAndHowToSetUpTheUpdater()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync(Page);

        Assert.Contains("data-testid=\"update-card\"", html, StringComparison.Ordinal);
        Assert.Contains("<strong>0.0.0-dev</strong>", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"update-missing\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-testid=\"update-available\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GlobalAdmin_SeesPolicyLastRunNewerReleaseAndBlock_Encoded()
    {
        WriteStatus(RolledBackStatus);
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync(Page);

        Assert.Contains("9.1.0 available", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://github.com/owner/repo/releases/tag/v9.1.0\"", html, StringComparison.Ordinal);
        Assert.Contains("daily at 04:15 (server time). Patch releases are installed automatically", html, StringComparison.Ordinal);
        Assert.Contains("rolled back</span>", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"update-blocked\"", html, StringComparison.Ordinal);
        Assert.Contains("2025-11-20 03:05 UTC", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"update-stale\"", html, StringComparison.Ordinal); // written long ago, task exists
        Assert.DoesNotContain("data-testid=\"update-missing\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GlobalAdmin_UnreadableFile_IsReported()
    {
        WriteStatus("{ not json");
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync(Page);

        Assert.Contains("data-testid=\"update-unreadable\"", html, StringComparison.Ordinal);
        Assert.Contains("<strong>0.0.0-dev</strong>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reader_NotConfigured_Missing_WrongSchema_TooLarge()
    {
        Assert.Equal(UpdaterStatusState.NotConfigured, (await Reader(null).ReadAsync()).State);
        Assert.Equal(UpdaterStatusState.Missing, (await Reader(factory.UpdateStatusFile).ReadAsync()).State);

        WriteStatus("""{ "schemaVersion": 2, "written": "2026-12-03T03:05:00Z" }""");
        var wrongSchema = await Reader(factory.UpdateStatusFile).ReadAsync();
        Assert.Equal(UpdaterStatusState.Unreadable, wrongSchema.State);
        Assert.Contains("schema version 2", wrongSchema.Problem, StringComparison.Ordinal);

        WriteStatus("""{ "schemaVersion": 1 }""");
        Assert.Equal(UpdaterStatusState.Unreadable, (await Reader(factory.UpdateStatusFile).ReadAsync()).State);

        WriteStatus("{\"schemaVersion\": 1, \"pad\": \"" + new string('x', UpdaterStatusFileReader.MaxBytes) + "\"}");
        Assert.Contains("larger than", (await Reader(factory.UpdateStatusFile).ReadAsync()).Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reader_ReadsTheUpdatersFile_AndDropsNonHttpsLinks()
    {
        WriteStatus(RolledBackStatus.Replace("https://github.com", "javascript://github.com", StringComparison.Ordinal));

        var read = await Reader(factory.UpdateStatusFile).ReadAsync();

        Assert.Equal(UpdaterStatusState.Available, read.State);
        var status = read.Status!;
        Assert.Equal(new DateTimeOffset(2025, 11, 20, 3, 5, 0, TimeSpan.Zero), status.WrittenAt);
        Assert.Equal(("PatchOnly", "04:15"), (status.AutomaticUpdates, status.ScheduleTime));
        Assert.Equal(UpdaterRun.RolledBack, status.LastRun!.Result);
        Assert.Equal(("0.0.0-dev", "9.1.0"), (status.LastRun.From, status.LastRun.Target));
        Assert.Equal("9.1.0", status.LatestRelease!.Version);
        Assert.Null(status.LatestRelease.Url);
        Assert.Equal(new UpdaterBlock("9.1.0", UpdaterRun.RolledBack), status.Blocked);
    }

    [Theory]
    [InlineData("1.4.0+3f2a9c1d0b7e4a5b6c7d8e9f0a1b2c3d4e5f6a7b", "1.4.0", "3f2a9c1d0b7e")]
    [InlineData("1.4.0+3f2a9c1d0b7e4a5b6c7d8e9f0a1b2c3d4e5f6a7b-dirty", "1.4.0", "3f2a9c1d0b7e-dirty")]
    [InlineData("0.0.0-dev", "0.0.0-dev", null)]
    [InlineData(null, "0.0.0-dev", null)]
    public void AppVersion_FromInformationalVersion(string? informational, string version, string? commit)
    {
        var app = new AssemblyAppVersion(informational);

        Assert.Equal((version, commit), (app.Version, app.Commit));
    }

    [Fact]
    public void AppVersion_OfThisBuild_IsAReleaseVersion() =>
        Assert.NotNull(ReleaseVersion.TryParse(new AssemblyAppVersion().Version));

    public void Dispose()
    {
        if (File.Exists(factory.UpdateStatusFile))
        {
            File.Delete(factory.UpdateStatusFile);
        }
    }

    private static UpdaterStatusFileReader Reader(string? path) =>
        new(Options.Create(new UpdaterStatusOptions { StatusFile = path }));

    private void WriteStatus(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(factory.UpdateStatusFile)!);
        File.WriteAllText(factory.UpdateStatusFile, json);
    }
}
