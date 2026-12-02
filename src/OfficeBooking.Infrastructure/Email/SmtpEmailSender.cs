using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using OfficeBooking.Application.Common.Branding;
using OfficeBooking.Application.Common.Email;

namespace OfficeBooking.Infrastructure.Email;

/// <summary>How the SMTP connection is secured (<see cref="SmtpOptions.Security"/>).</summary>
public enum SmtpSecurity
{
    /// <summary>TLS on connect for port 465, otherwise STARTTLS when the server offers it.</summary>
    Auto = 0,

    /// <summary>Plain connection (an internal relay on port 25 without TLS).</summary>
    None = 1,

    /// <summary>STARTTLS is required (typically port 587).</summary>
    StartTls = 2,

    /// <summary>TLS from the first byte (typically port 465).</summary>
    SslOnConnect = 3,
}

/// <summary>
/// SMTP server for outgoing e-mail (T30, ADR-056), configuration section <c>Smtp</c>. The password belongs in a secret
/// store or an environment variable (<c>Smtp__Password</c>), never in <c>appsettings.json</c> in the repository.
/// </summary>
public sealed class SmtpOptions
{
    public const string SectionName = "Smtp";

    public string? Host { get; set; }

    public int Port { get; set; } = 25;

    public SmtpSecurity Security { get; set; } = SmtpSecurity.Auto;

    /// <summary>Leave empty for a relay that accepts the app server without sign-in.</summary>
    public string? Username { get; set; }

    public string? Password { get; set; }

    /// <summary>Sender address (<c>no-reply@company.example</c>).</summary>
    public string? FromAddress { get; set; }

    /// <summary>Sender display name; empty = the app name from System settings (T31).</summary>
    public string? FromName { get; set; }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The configuration problems that stop sending (empty when all is fine).</summary>
    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(Host))
        {
            errors.Add($"'{SectionName}:{nameof(Host)}' is required to send e-mail.");
        }

        if (Port is < 1 or > 65535)
        {
            errors.Add($"'{SectionName}:{nameof(Port)}' must be between 1 and 65535.");
        }

        if (!Enum.IsDefined(Security))
        {
            errors.Add($"'{SectionName}:{nameof(Security)}' must be one of {string.Join(", ", Enum.GetNames<SmtpSecurity>())}.");
        }

        if (string.IsNullOrWhiteSpace(FromAddress) || !MailboxAddress.TryParse(FromAddress, out _))
        {
            errors.Add($"'{SectionName}:{nameof(FromAddress)}' must be a valid e-mail address.");
        }

        if (!string.IsNullOrEmpty(Username) && string.IsNullOrEmpty(Password))
        {
            errors.Add($"'{SectionName}:{nameof(Password)}' is required when '{SectionName}:{nameof(Username)}' is set.");
        }

        if (Timeout <= TimeSpan.Zero)
        {
            errors.Add($"'{SectionName}:{nameof(Timeout)}' must be positive.");
        }

        return errors;
    }
}

/// <summary>
/// <see cref="IEmailSender"/> over SMTP with MailKit: one connection per message (a few e-mails a month). Certificate
/// validation uses the machine's trust store (MailKit's default) – no bypass.
/// </summary>
public sealed class SmtpEmailSender(IOptions<SmtpOptions> options, IBrandingProvider branding) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var settings = options.Value;
        var problems = settings.Validate();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException("SMTP is not configured: " + string.Join(" ", problems));
        }

        var host = settings.Host!;
        var from = settings.FromAddress!;

        var mime = new MimeMessage();
        var fromName = string.IsNullOrWhiteSpace(settings.FromName)
            ? (await branding.GetAsync(cancellationToken).ConfigureAwait(false)).Name
            : settings.FromName;
        mime.From.Add(new MailboxAddress(fromName, from));
        mime.To.Add(new MailboxAddress(message.ToName, message.ToAddress));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder { TextBody = message.TextBody, HtmlBody = message.HtmlBody }.ToMessageBody();

        using var client = new SmtpClient { Timeout = (int)settings.Timeout.TotalMilliseconds };
        await client.ConnectAsync(host, settings.Port, SocketOptions(settings), cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(settings.Username))
        {
            await client.AuthenticateAsync(settings.Username, settings.Password ?? string.Empty, cancellationToken).ConfigureAwait(false);
        }

        await client.SendAsync(mime, cancellationToken).ConfigureAwait(false);
        await client.DisconnectAsync(quit: true, cancellationToken).ConfigureAwait(false);
    }

    public EmailSenderStatus GetStatus()
    {
        var settings = options.Value;
        var server = string.IsNullOrWhiteSpace(settings.Host)
            ? null
            : $"{settings.Host}:{settings.Port} ({settings.Security}{(string.IsNullOrEmpty(settings.Username) ? string.Empty : ", sign-in")})";
        return new EmailSenderStatus(server, string.IsNullOrWhiteSpace(settings.FromAddress) ? null : settings.FromAddress, settings.Validate());
    }

    private static SecureSocketOptions SocketOptions(SmtpOptions settings) => settings.Security switch
    {
        SmtpSecurity.None => SecureSocketOptions.None,
        SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
        SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
        _ => SecureSocketOptions.Auto,
    };
}
