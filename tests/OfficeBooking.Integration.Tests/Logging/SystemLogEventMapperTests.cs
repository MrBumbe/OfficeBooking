using System.Text.Json;
using OfficeBooking.Infrastructure.Logging;
using Serilog.Events;
using Serilog.Parsing;

namespace OfficeBooking.Integration.Tests.Logging;

/// <summary>Column mapping of the system_logs sink (pure unit tests – no database).</summary>
public class SystemLogEventMapperTests
{
    private static readonly MessageTemplateParser Parser = new();

    [Theory]
    [InlineData(LogEventLevel.Verbose, "Trace")]
    [InlineData(LogEventLevel.Debug, "Debug")]
    [InlineData(LogEventLevel.Information, "Information")]
    [InlineData(LogEventLevel.Warning, "Warning")]
    [InlineData(LogEventLevel.Error, "Error")]
    [InlineData(LogEventLevel.Fatal, "Critical")]
    public void LevelName_UsesRequirementNames(LogEventLevel level, string expected) =>
        Assert.Equal(expected, SystemLogEventMapper.LevelName(level));

    [Fact]
    public void Map_MovesWellKnownPropertiesToColumns_AndKeepsTheRestAsJson()
    {
        var siteId = Guid.NewGuid();
        var logEvent = Event(
            LogEventLevel.Warning,
            "Desk {DeskCode} already booked by {Username}",
            exception: null,
            ("DeskCode", "A07"),
            ("Username", "DOMAIN\\jdoe"),
            ("Module", "Booking"),
            ("Action", "CreateBooking"),
            ("SiteId", siteId),
            ("CorrelationId", "0HN:00000001"),
            ("RequestPath", "/book"),
            ("Attempt", 2));

        var row = SystemLogEventMapper.Map(logEvent);

        Assert.Equal("Warning", row.Level);
        Assert.Equal("Desk A07 already booked by DOMAIN\\jdoe", row.Message); // strings rendered without quotes
        Assert.Equal("Desk {DeskCode} already booked by {Username}", row.MessageTemplate);
        Assert.Equal("Booking", row.Module);
        Assert.Equal("CreateBooking", row.Action);
        Assert.Equal("DOMAIN\\jdoe", row.Username);
        Assert.Equal(siteId, row.SiteId);
        Assert.Equal("0HN:00000001", row.CorrelationId);
        Assert.Equal("/book", row.RequestPath);
        Assert.Equal(TimeSpan.Zero, row.Timestamp.Offset);
        Assert.Null(row.Exception);
        Assert.Null(row.StackTrace);

        using var json = JsonDocument.Parse(row.Properties!);
        var names = json.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Attempt", "DeskCode"], names);
        Assert.Equal(2, json.RootElement.GetProperty("Attempt").GetInt32());
    }

    [Fact]
    public void Map_StoresExceptionTypeMessageAndFullStackTrace()
    {
        Exception exception;
        try
        {
            throw new InvalidOperationException("outer", new ArgumentException("inner cause"));
        }
        catch (InvalidOperationException ex)
        {
            exception = ex;
        }

        var row = SystemLogEventMapper.Map(Event(LogEventLevel.Error, "Failed", exception));

        Assert.Equal("Error", row.Level);
        Assert.Equal("System.InvalidOperationException: outer", row.Exception);
        Assert.Contains(nameof(Map_StoresExceptionTypeMessageAndFullStackTrace), row.StackTrace, StringComparison.Ordinal);
        Assert.Contains("inner cause", row.StackTrace, StringComparison.Ordinal);
        Assert.Null(row.Properties);
    }

    [Fact]
    public void Map_TruncatesColumnsToTheirMaxLength_AndParsesSiteIdText()
    {
        var siteId = Guid.NewGuid();
        var logEvent = Event(LogEventLevel.Information, "x", null,
            ("Module", new string('m', 500)),
            ("RequestPath", "/" + new string('p', 5000)),
            ("SiteId", siteId.ToString()));

        var row = SystemLogEventMapper.Map(logEvent);

        Assert.Equal(Domain.Logging.SystemLog.ModuleMaxLength, row.Module!.Length);
        Assert.Equal(Domain.Logging.SystemLog.RequestPathMaxLength, row.RequestPath!.Length);
        Assert.Equal(siteId, row.SiteId);
    }

    [Fact]
    public void Map_IgnoresSiteIdThatIsNoGuid()
    {
        var row = SystemLogEventMapper.Map(Event(LogEventLevel.Information, "x", null, ("SiteId", "not-a-guid")));

        Assert.Null(row.SiteId);
    }

    private static LogEvent Event(LogEventLevel level, string template, Exception? exception, params (string Name, object Value)[] properties) =>
        new(
            DateTimeOffset.Now,
            level,
            exception,
            Parser.Parse(template),
            properties.Select(p => new LogEventProperty(p.Name, new ScalarValue(p.Value))));
}
