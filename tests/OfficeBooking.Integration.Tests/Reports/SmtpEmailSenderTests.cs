using System.Net;
using System.Net.Sockets;
using System.Text;
using OfficeBooking.Application.Common.Branding;
using OfficeBooking.Application.Common.Email;
using OfficeBooking.Infrastructure.Email;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Reports;

/// <summary>
/// SMTP sending of the report e-mail (T30, ADR-056) against a minimal in-process SMTP server: envelope, headers and both
/// bodies; and the checks of the <c>Smtp</c> configuration section.
/// </summary>
[Trait("Category", "Integration")]
public class SmtpEmailSenderTests
{
    [Fact]
    public async Task SendAsync_DeliversTextAndHtml_ToTheConfiguredServer()
    {
        using var server = new TinySmtpServer();
        var serverTask = server.AcceptOneAsync();
        var sender = new SmtpEmailSender(Microsoft.Extensions.Options.Options.Create(new SmtpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Security = SmtpSecurity.None,
            FromAddress = "no-reply@company.example",
            FromName = "Desk booking",
        }), Branding("Acme Desks"));

        await sender.SendAsync(new EmailMessage(
            "jane.doe@company.example", "Jane Doe", "Monthly desk booking report – February 2027", "Plain link text", "<p>Html link</p>"));
        var session = await serverTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Contains("MAIL FROM:<no-reply@company.example>", session.Commands);
        Assert.Contains("RCPT TO:<jane.doe@company.example>", session.Commands);
        Assert.Contains("From: Desk booking <no-reply@company.example>", session.Data, StringComparison.Ordinal);
        Assert.Contains("To: Jane Doe <jane.doe@company.example>", session.Data, StringComparison.Ordinal);
        Assert.Contains("Subject: ", session.Data, StringComparison.Ordinal);
        Assert.Contains("February 2027", session.Data, StringComparison.Ordinal);
        Assert.Contains("multipart/alternative", session.Data, StringComparison.Ordinal);
        Assert.Contains("Plain link text", session.Data, StringComparison.Ordinal);
        Assert.Contains("<p>Html link</p>", session.Data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_WithoutFromName_UsesTheAppName()
    {
        using var server = new TinySmtpServer();
        var serverTask = server.AcceptOneAsync();
        var sender = new SmtpEmailSender(Microsoft.Extensions.Options.Options.Create(new SmtpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Security = SmtpSecurity.None,
            FromAddress = "no-reply@company.example",
        }), Branding("Acme Desks"));

        await sender.SendAsync(new EmailMessage("jane.doe@company.example", "Jane Doe", "Subject", "Text", "<p>Html</p>"));
        var session = await serverTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Contains("From: Acme Desks <no-reply@company.example>", session.Data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_HidesThePassword_AndSendRefusesAnIncompleteConfiguration()
    {
        var configured = new SmtpEmailSender(Microsoft.Extensions.Options.Options.Create(new SmtpOptions
        {
            Host = "smtp.company.example", Port = 587, Security = SmtpSecurity.StartTls,
            Username = "svc-booking", Password = "secret-value", FromAddress = "no-reply@company.example",
        }), Branding("Acme Desks"));
        var status = configured.GetStatus();
        Assert.True(status.IsConfigured);
        Assert.Equal("smtp.company.example:587 (StartTls, sign-in)", status.Server);
        Assert.DoesNotContain("secret-value", status.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("svc-booking", status.ToString(), StringComparison.Ordinal);

        var empty = new SmtpEmailSender(Microsoft.Extensions.Options.Options.Create(new SmtpOptions()), Branding("Acme Desks"));
        Assert.False(empty.GetStatus().IsConfigured);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            empty.SendAsync(new EmailMessage("a@company.example", "A", "S", "T", "H")));
        Assert.Contains("Smtp:Host", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Options_ListEveryProblem()
    {
        Assert.Empty(new SmtpOptions { Host = "smtp.company.example", FromAddress = "no-reply@company.example" }.Validate());

        var errors = new SmtpOptions { Host = " ", Port = 0, FromAddress = "not an address", Username = "svc", Timeout = TimeSpan.Zero }.Validate();
        Assert.Equal(5, errors.Count);
        Assert.Contains(errors, e => e.Contains("Smtp:Password", StringComparison.Ordinal));
    }

    private static IBrandingProvider Branding(string name) => new FixedBrandingProvider(new AppBranding(name, true, true, null));

    private sealed record SmtpSession(List<string> Commands, string Data);

    /// <summary>Accepts one plain SMTP session and records it (no TLS, no auth).</summary>
    private sealed class TinySmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public TinySmtpServer() => _listener.Start();

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public async Task<SmtpSession> AcceptOneAsync()
        {
            using var client = await _listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            List<string> commands = [];
            var data = new StringBuilder();

            await writer.WriteLineAsync("220 localhost ready");
            while (await reader.ReadLineAsync() is { } line)
            {
                commands.Add(line);
                var verb = line.Split(' ', 2)[0].ToUpperInvariant();
                switch (verb)
                {
                    case "EHLO":
                        await writer.WriteLineAsync("250-localhost");
                        await writer.WriteLineAsync("250 8BITMIME");
                        break;
                    case "DATA":
                        await writer.WriteLineAsync("354 go ahead");
                        while (await reader.ReadLineAsync() is { } dataLine && dataLine != ".")
                        {
                            data.Append(dataLine).Append('\n');
                        }

                        await writer.WriteLineAsync("250 queued");
                        break;
                    case "QUIT":
                        await writer.WriteLineAsync("221 bye");
                        return new SmtpSession(commands, data.ToString());
                    default:
                        await writer.WriteLineAsync("250 ok");
                        break;
                }
            }

            return new SmtpSession(commands, data.ToString());
        }

        public void Dispose() => _listener.Stop();
    }
}
