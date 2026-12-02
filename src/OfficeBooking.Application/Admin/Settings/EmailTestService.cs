using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Common.Branding;
using OfficeBooking.Application.Common.Email;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Application.Admin.Settings;

/// <summary>E-mail status for the System settings page (T30b).</summary>
/// <param name="Sender">SMTP configuration without secrets.</param>
/// <param name="ReportMailEnabled">The monthly report e-mail is switched on (<see cref="ReportMailOptions.Enabled"/>).</param>
/// <param name="RecipientAddress">The Global Admin's own address from the directory; <c>null</c> = no test possible.</param>
public sealed record EmailTestStatus(EmailSenderStatus Sender, bool ReportMailEnabled, string? RecipientAddress)
{
    public bool CanSendTest => Sender.IsConfigured && RecipientAddress is not null;
}

/// <summary>
/// "Send test e-mail" for Global Admins (T30b, ADR-056): sends a short message with no data to the admin's <b>own</b>
/// directory address through the configured SMTP server, so the settings can be checked before the first report e-mail.
/// Works also while <see cref="ReportMailOptions.Enabled"/> is off.
/// </summary>
public interface IEmailTestService
{
    Task<AdminResult<EmailTestStatus>> GetStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Ok when the SMTP server accepted the message; Invalid (field <see cref="EmailTestService.ErrorField"/>) with the reason otherwise
    /// – not configured, no own address, or the server's error.
    /// </summary>
    Task<AdminResult> SendTestAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IEmailTestService"/>
public sealed partial class EmailTestService(
    IAppDbContext db,
    IAccessScope scope,
    ICurrentActor actor,
    IEmailSender sender,
    IBrandingProvider branding,
    IOptions<ReportMailOptions> reportMail,
    IClock clock,
    ILogger<EmailTestService> logger) : IEmailTestService
{
    public const string ErrorField = "Email";

    public async Task<AdminResult<EmailTestStatus>> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!scope.IsGlobalAdmin)
        {
            LogForbidden("ViewEmailStatus");
            return AdminResult<EmailTestStatus>.From(AdminResult.Forbidden());
        }

        var (address, _) = await OwnAddressAsync(cancellationToken).ConfigureAwait(false);
        return AdminResult<EmailTestStatus>.Ok(new EmailTestStatus(sender.GetStatus(), reportMail.Value.Enabled, address));
    }

    public async Task<AdminResult> SendTestAsync(CancellationToken cancellationToken = default)
    {
        const string action = "SendTestEmail";
        using var _ = logger.BeginOperation(ReportMailService.Module, action);
        if (!scope.IsGlobalAdmin)
        {
            LogForbidden(action);
            return AdminResult.Forbidden();
        }

        var status = sender.GetStatus();
        if (!status.IsConfigured)
        {
            LogNotConfigured();
            return AdminResult.Invalid(ErrorField, "SMTP is not configured: " + string.Join(" ", status.Problems));
        }

        var (address, name) = await OwnAddressAsync(cancellationToken).ConfigureAwait(false);
        if (address is null)
        {
            return AdminResult.Invalid(ErrorField, "Your account has no e-mail address in the directory.");
        }

        try
        {
            var appName = (await branding.GetAsync(cancellationToken).ConfigureAwait(false)).Name;
            await sender.SendAsync(Message(address, name, appName), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(ex);
            return AdminResult.Invalid(ErrorField, $"The SMTP server did not accept the test e-mail: {ex.GetType().Name}: {ex.Message}");
        }

        LogSent();
        return AdminResult.Ok();
    }

    private EmailMessage Message(string address, string name, string appName)
    {
        var sentAt = clock.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        var text = $"Hello {name},\r\n\r\nThis is a test e-mail from {appName}, sent by {actor.Name} at {sentAt}. "
                   + "If you can read it, the SMTP settings work.\r\n";
        var html = "<!DOCTYPE html><html><body style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px\">"
                   + $"<p>Hello {WebUtility.HtmlEncode(name)},</p><p>This is a test e-mail from {WebUtility.HtmlEncode(appName)}, sent by "
                   + $"{WebUtility.HtmlEncode(actor.Name)} at {sentAt}. If you can read it, the SMTP settings work.</p></body></html>";
        return new EmailMessage(address, name, $"{appName} – test e-mail", text, html);
    }

    private async Task<(string? Address, string Name)> OwnAddressAsync(CancellationToken cancellationToken)
    {
        if (actor.UserId is not { } userId)
        {
            return (null, actor.Name);
        }

        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Email, u.DisplayName })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return (string.IsNullOrWhiteSpace(user?.Email) ? null : user.Email, user?.DisplayName ?? actor.Name);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin action {Action} denied: Global Admin only")]
    private partial void LogForbidden(string action);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Test e-mail not sent: SMTP is not configured")]
    private partial void LogNotConfigured();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Test e-mail to the signed-in Global Admin failed")]
    private partial void LogFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Test e-mail sent to the signed-in Global Admin")]
    private partial void LogSent();
}
