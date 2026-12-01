using OfficeBooking.Application.Common.Email;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Integration.Tests.Fixtures;

/// <summary>Records sent messages instead of sending them; fails a number of times per address on request.</summary>
internal sealed class RecordingEmailSender : IEmailSender
{
    private readonly Dictionary<string, int> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _failed = new(StringComparer.OrdinalIgnoreCase);

    public List<EmailMessage> Messages { get; } = [];

    /// <summary>What <see cref="GetStatus"/> reports (configured by default).</summary>
    public EmailSenderStatus Status { get; set; } = new("smtp.company.example:25 (Auto)", "no-reply@company.example", []);

    public void FailFor(string address, int times) => _failures[address] = times;

    public int FailedAttempts(string address) => _failed.GetValueOrDefault(address);

    public IEnumerable<EmailMessage> To(User user) => Messages.Where(m => string.Equals(m.ToAddress, user.Email, StringComparison.OrdinalIgnoreCase));

    public EmailSenderStatus GetStatus() => Status;

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_failures.TryGetValue(message.ToAddress, out var left) && left > 0)
        {
            _failures[message.ToAddress] = left - 1;
            _failed[message.ToAddress] = _failed.GetValueOrDefault(message.ToAddress) + 1;
            throw new InvalidOperationException("SMTP down");
        }

        Messages.Add(message);
        return Task.CompletedTask;
    }
}
