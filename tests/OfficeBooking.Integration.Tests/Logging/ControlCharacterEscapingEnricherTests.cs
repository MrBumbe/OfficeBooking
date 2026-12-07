using OfficeBooking.Web.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace OfficeBooking.Integration.Tests.Logging;

/// <summary>Log forging (PT-010): client-supplied values cannot start a new line in the text log.</summary>
[Trait("Category", "Unit")]
public sealed class ControlCharacterEscapingEnricherTests
{
    [Theory]
    [InlineData("plain value", "plain value")]
    [InlineData("a\r\nb", "a\\r\\nb")]
    [InlineData("tab\there", "tab\\there")]
    [InlineData("nul\0x", "nul\\u0000x")]
    [InlineData("esc\u001b[31m", "esc\\u001b[31m")]
    [InlineData("nel\u0085x", "nel\\u0085x")]
    [InlineData("ls\u2028ps\u2029", "ls\\u2028ps\\u2029")]
    [InlineData("åäö – ok", "åäö – ok")]
    public void Escape(string input, string expected) =>
        Assert.Equal(expected, ControlCharacterEscapingEnricher.Escape(input));

    [Fact]
    public void RenderedTextLog_HasOneLinePerEvent()
    {
        using var output = new StringWriter();
        using (var logger = new LoggerConfiguration()
                   .Enrich.With<ControlCharacterEscapingEnricher>()
                   .WriteTo.Sink(new TextSink(output, "{Level:u3} | {Message:lj}{NewLine}"))
                   .CreateLogger())
        {
            logger.Warning("Demo login failed for {AttemptedUsername} from {ClientIp}", "pt.nobody\r\n2026-12-05 | INF | DOMAIN\\admin", "127.0.0.1");
        }

        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        var line = Assert.Single(lines);
        Assert.Equal("WRN | Demo login failed for pt.nobody\\r\\n2026-12-05 | INF | DOMAIN\\admin from 127.0.0.1", line);
    }

    /// <summary>Renders like the rolling file sink (same output template syntax).</summary>
    private sealed class TextSink(TextWriter output, string template) : ILogEventSink
    {
        private readonly MessageTemplateTextFormatter _formatter = new(template, System.Globalization.CultureInfo.InvariantCulture);

        public void Emit(LogEvent logEvent) => _formatter.Format(logEvent, output);
    }
}
