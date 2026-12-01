using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests;

[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class HealthEndpointTests(PostgresWebApplicationFactory factory)
{
    [Fact]
    public async Task Health_WithReachableDatabase_ReturnsOkAndHealthyDatabaseCheck()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", json.RootElement.GetProperty("status").GetString());
        var database = json.RootElement.GetProperty("checks").EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == "database");
        Assert.Equal("Healthy", database.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Health_WithUnreachableDatabase_Returns503AndHidesErrorDetails()
    {
        // Port 1 on loopback: nothing listens there, connection is refused immediately.
        const string badConnectionString =
            "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=not-a-secret;Timeout=2";
        using var badFactory = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:OfficeBooking", badConnectionString);
            b.UseSetting("Database:MigrateAtStartup", "false");
            b.UseSetting("Database:SeedDevData", "false");
        });
        using var client = badFactory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("\"status\":\"Unhealthy\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("exception", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HomePage_ReturnsOk()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

[Trait("Category", "Integration")]
public class StartupConfigurationTests
{
    [Fact]
    public void Startup_WithoutConnectionString_FailsWithHelpfulMessage()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:OfficeBooking", "");
        });

        var ex = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("ConnectionStrings:OfficeBooking", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_WithReportMailEnabledButNoSmtp_ListsTheMissingSettings()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:OfficeBooking", "Host=127.0.0.1;Database=unused");
            b.UseSetting("ReportMail:Enabled", "true");
        });

        var ex = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("ReportMail:BaseUrl", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Smtp:Host", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Smtp:FromAddress", ex.Message, StringComparison.Ordinal);
    }
}
