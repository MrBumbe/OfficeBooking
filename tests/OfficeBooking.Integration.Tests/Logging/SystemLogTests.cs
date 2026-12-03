using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OfficeBooking.Domain.Logging;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Infrastructure.Persistence.PostgreSql;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Logging;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Logging;

/// <summary>Serilog pipeline end to end: system_logs sink, rolling file, exception handler, startup log (T08).</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public partial class SystemLogTests(PostgresWebApplicationFactory factory)
{
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task ForcedException_IsLoggedToDatabaseWithAllFields_AndPageShowsOnlyTheCorrelationId()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(DevEndpoints.ThrowPath, UriKind.Relative));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Something went wrong", html, StringComparison.Ordinal);
        Assert.DoesNotContain(DevEndpoints.ThrowMessage, html, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", html, StringComparison.Ordinal);
        var correlationId = CorrelationIdOnPage().Match(html).Groups["id"].Value;
        Assert.False(string.IsNullOrEmpty(correlationId));

        var error = await WaitForLogAsync(factory.Services, l => l.CorrelationId == correlationId && l.Level == "Error");

        Assert.Equal("Unhandled exception while processing {RequestMethod} {Path}", error.MessageTemplate);
        Assert.Equal("Unhandled exception while processing GET " + DevEndpoints.ThrowPath, error.Message);
        Assert.Equal(UnhandledExceptionHandler.Module, error.Module);
        Assert.False(string.IsNullOrEmpty(error.Action));
        Assert.Equal(PostgresWebApplicationFactory.DefaultUser, error.Username);
        Assert.Equal(DevEndpoints.ThrowPath, error.RequestPath);
        Assert.Equal("System.InvalidOperationException: " + DevEndpoints.ThrowMessage, error.Exception);
        Assert.Contains("DevEndpoints.ThrowForcedException", error.StackTrace, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.Zero, error.Timestamp.Offset);
        Assert.True(DateTimeOffset.UtcNow - error.Timestamp < TimeSpan.FromMinutes(1));
        using (var properties = JsonDocument.Parse(error.Properties!))
        {
            Assert.Equal(typeof(UnhandledExceptionHandler).FullName, properties.RootElement.GetProperty("SourceContext").GetString());
        }

        // Logged exactly once at Error (framework diagnostics suppressed); the request summary is a Warning.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var related = await WaitForAsync(async () =>
        {
            var rows = await db.SystemLogs.AsNoTracking().Where(l => l.CorrelationId == correlationId).ToListAsync();
            return rows.Any(r => r.Level == "Warning") ? rows : null;
        });
        Assert.Single(related, r => r.Level == "Error");
        var summary = Assert.Single(related, r => r.Level == "Warning");
        Assert.Contains("responded 500", summary.Message, StringComparison.Ordinal);
        Assert.Equal(LoggingSetup.RequestModule, summary.Module);
        Assert.Equal(PostgresWebApplicationFactory.DefaultUser, summary.Username);
    }

    [Fact]
    public async Task ForcedException_IsWrittenToTheRollingFile()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(new Uri(DevEndpoints.ThrowPath, UriKind.Relative));
        var correlationId = CorrelationIdOnPage().Match(await response.Content.ReadAsStringAsync()).Groups["id"].Value;
        Assert.False(string.IsNullOrEmpty(correlationId));

        var line = await WaitForAsync(() =>
        {
            var lines = ReadLogFileLines();
            var match = lines.FirstOrDefault(l => l.Contains(correlationId, StringComparison.Ordinal) && l.Contains("| ERR |", StringComparison.Ordinal));
            return Task.FromResult(match is null ? null : string.Join('\n', lines.SkipWhile(l => l != match).Take(3)));
        });

        Assert.Contains(PostgresWebApplicationFactory.DefaultUser, line, StringComparison.Ordinal);
        Assert.Contains(UnhandledExceptionHandler.Module + "/", line, StringComparison.Ordinal);
        Assert.Contains("Unhandled exception while processing GET " + DevEndpoints.ThrowPath, line, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException: " + DevEndpoints.ThrowMessage, line, StringComparison.Ordinal);
        Assert.Contains("DevEndpoints.ThrowForcedException", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ForcedException_ForJsonClient_ReturnsProblemDetailsWithCorrelationIdButNoDetails()
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(DevEndpoints.ThrowPath, UriKind.Relative));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(500, json.RootElement.GetProperty("status").GetInt32());
        var correlationId = json.RootElement.GetProperty("correlationId").GetString();
        Assert.False(string.IsNullOrEmpty(correlationId));
        Assert.DoesNotContain(DevEndpoints.ThrowMessage, body, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", body, StringComparison.Ordinal);

        var error = await WaitForLogAsync(factory.Services, l => l.CorrelationId == correlationId && l.Level == "Error");
        Assert.NotNull(error.StackTrace);
    }

    [Fact]
    public async Task SuccessfulRequest_SummaryGoesToFileButNotToDatabase()
    {
        using var client = factory.CreateClient();
        var marker = "/MyBookings?probe=" + Guid.NewGuid().ToString("N");

        using var response = await client.GetAsync(new Uri(marker, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await WaitForAsync(() => Task.FromResult(ReadLogFileLines().Any(l => l.Contains("HTTP GET /MyBookings responded 200", StringComparison.Ordinal)) ? "ok" : null));
        // A later event proves the database sink has flushed past the request.
        var correlationId = await ForceErrorAsync(client);
        await WaitForLogAsync(factory.Services, l => l.CorrelationId == correlationId && l.Level == "Error");

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.SystemLogs.AnyAsync(l => l.RequestPath == "/MyBookings" && l.Message.Contains("responded 200")));
    }

    [Fact]
    public async Task Startup_LogsConfigSourcedAdminGroups_AndWarnsAboutBootstrapAdmins()
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("Authorization:BootstrapGlobalAdmins:0", "DOMAIN\\test.bootstrap"));

        var groups = await WaitForLogAsync(host.Services, l => l.Module == AdminConfigurationLog.Module && l.Level == "Information");
        var bootstrap = await WaitForLogAsync(host.Services, l => l.Module == AdminConfigurationLog.Module && l.Level == "Warning");

        Assert.Equal(AdminConfigurationLog.Action, groups.Action);
        Assert.Contains(PostgresWebApplicationFactory.GlobalAdminGroup, groups.Message, StringComparison.Ordinal);
        Assert.Contains("DOMAIN\\test.bootstrap", bootstrap.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MigratingAnEmptyDatabase_LogsNoErrors()
    {
        // Checked in the host's own log file: the database sink cannot write before the schema exists (it retries later).
        var connectionString = await factory.CreateEmptyDatabaseAsync();
        var logDirectory = Path.Combine(factory.LogDirectory, "empty-db-" + Guid.NewGuid().ToString("N"));
        using (var host = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:OfficeBooking", connectionString);
            b.UseSetting("Database:SeedDevData", "false");
            b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Serilog:WriteTo:File:Args:path"] = Path.Combine(logDirectory, "officebooking-.log"),
            }));
        }))
        {
            _ = host.Services; // starts the host: migrates the empty database
        }

        var lines = ReadLogFileLines(logDirectory);
        Assert.Contains(lines, l => l.Contains("pending migration", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("| ERR |", StringComparison.Ordinal) || l.Contains("| FTL |", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(nameof(RelationalEventId.CommandError))]
    [InlineData(nameof(RelationalEventId.ConnectionError))]
    [InlineData(nameof(RelationalEventId.TransactionError))]
    [InlineData(nameof(CoreEventId.SaveChangesFailed))]
    [InlineData(nameof(CoreEventId.QueryIterationFailed))]
    public void EfFailureEvents_AreDebug_TheCallerLogsTheException(string eventName)
    {
        // A connection cancelled while the host shuts down (background job) logged ConnectionError at Error (CI, T35g).
        var eventId = (EventId)(typeof(RelationalEventId).GetField(eventName) ?? typeof(CoreEventId).GetField(eventName))!.GetValue(null)!;
        var warnings = new DbContextOptionsBuilder().ConfigureAppLogging().Options
            .FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()!.WarningsConfiguration;

        Assert.Equal(LogLevel.Debug, warnings.GetLevel(eventId));
    }

    [Fact]
    public async Task Writer_RoundTripsAllColumnsIncludingNulls()
    {
        var siteId = Guid.NewGuid();
        var marker = "writer-" + Guid.NewGuid().ToString("N");
        var full = new SystemLog
        {
            Timestamp = new DateTimeOffset(2031, 3, 4, 5, 6, 7, TimeSpan.Zero),
            Level = "Error",
            Message = "full " + marker,
            MessageTemplate = "full {Marker}",
            Module = "Booking",
            Action = "CreateBooking",
            Username = "DOMAIN\\test.user1",
            SiteId = siteId,
            Exception = "System.Exception: boom",
            StackTrace = "System.Exception: boom\n   at X.Y()",
            CorrelationId = marker,
            RequestPath = "/book",
            Properties = "{\"Marker\":\"" + marker + "\"}",
        };
        var minimal = new SystemLog { Timestamp = full.Timestamp, Level = "Information", Message = "minimal " + marker };

        var writer = new PostgreSqlSystemLogWriter(factory.ConnectionString);
        await using (writer)
        {
            await writer.WriteAsync([full, minimal], CancellationToken.None);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await db.SystemLogs.AsNoTracking().Where(l => l.Message.EndsWith(marker)).OrderBy(l => l.Id).ToListAsync();

        Assert.Equal(2, rows.Count);
        var stored = rows[0];
        Assert.Equal(full.Timestamp, stored.Timestamp);
        Assert.Equal(full.Level, stored.Level);
        Assert.Equal(full.Message, stored.Message);
        Assert.Equal(full.MessageTemplate, stored.MessageTemplate);
        Assert.Equal(full.Module, stored.Module);
        Assert.Equal(full.Action, stored.Action);
        Assert.Equal(full.Username, stored.Username);
        Assert.Equal(siteId, stored.SiteId);
        Assert.Equal(full.Exception, stored.Exception);
        Assert.Equal(full.StackTrace, stored.StackTrace);
        Assert.Equal(full.CorrelationId, stored.CorrelationId);
        Assert.Equal(full.RequestPath, stored.RequestPath);
        using (var json = JsonDocument.Parse(stored.Properties!))
        {
            Assert.Equal(marker, json.RootElement.GetProperty("Marker").GetString());
        }

        Assert.Null(rows[1].Module);
        Assert.Null(rows[1].SiteId);
        Assert.Null(rows[1].Properties);
        Assert.Null(rows[1].CorrelationId);
    }

    private static async Task<string> ForceErrorAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri(DevEndpoints.ThrowPath, UriKind.Relative));
        return CorrelationIdOnPage().Match(await response.Content.ReadAsStringAsync()).Groups["id"].Value;
    }

    private static async Task<SystemLog> WaitForLogAsync(IServiceProvider services, System.Linq.Expressions.Expression<Func<SystemLog, bool>> predicate)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await WaitForAsync(() => db.SystemLogs.AsNoTracking().OrderBy(l => l.Id).FirstOrDefaultAsync(predicate));
    }

    private static async Task<T> WaitForAsync<T>(Func<Task<T?>> probe)
        where T : class
    {
        var deadline = DateTime.UtcNow + FlushTimeout;
        while (true)
        {
            if (await probe() is { } result)
            {
                return result;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Expected log entry was not written in time.");
            }

            await Task.Delay(100);
        }
    }

    private List<string> ReadLogFileLines() => ReadLogFileLines(factory.LogDirectory);

    private static List<string> ReadLogFileLines(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var lines = new List<string>();
        foreach (var file in Directory.GetFiles(directory, "*.log"))
        {
            // The file sink keeps the file open – share read/write.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    [GeneratedRegex("data-testid=\"correlation-id\">(?<id>[^<]+)<")]
    private static partial Regex CorrelationIdOnPage();
}
