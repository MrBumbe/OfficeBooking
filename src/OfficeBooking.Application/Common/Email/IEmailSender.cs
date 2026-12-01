namespace OfficeBooking.Application.Common.Email;

/// <summary>An e-mail to one recipient: a plain-text body and an HTML alternative.</summary>
/// <param name="ToAddress">Recipient address (from the directory).</param>
/// <param name="ToName">Recipient display name.</param>
/// <param name="Subject">Subject line.</param>
/// <param name="TextBody">Plain-text body.</param>
/// <param name="HtmlBody">HTML body (all user-provided text already encoded).</param>
public sealed record EmailMessage(string ToAddress, string ToName, string Subject, string TextBody, string HtmlBody);

/// <summary>What the sender is configured to use – for the admin status card; never contains a password.</summary>
/// <param name="Server">For example <c>smtp.company.example:587 (StartTls, sign-in)</c>; <c>null</c> when no server is set.</param>
/// <param name="FromAddress">Sender address, or <c>null</c>.</param>
/// <param name="Problems">Configuration problems that stop sending (empty = ready).</param>
public sealed record EmailSenderStatus(string? Server, string? FromAddress, IReadOnlyList<string> Problems)
{
    public bool IsConfigured => Problems.Count == 0;
}

/// <summary>
/// Sends e-mail (T30, ADR-056). Implemented in Infrastructure over SMTP (configuration section <c>Smtp</c>). Throws when
/// the message could not be handed to the server – callers decide about retries.
/// </summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);

    /// <summary>The current configuration, without secrets.</summary>
    EmailSenderStatus GetStatus();
}
