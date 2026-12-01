using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Integration;
using OfficeBooking.Domain.Reports;
using OfficeBooking.Domain.Settings;

namespace OfficeBooking.Domain.Tests;

public class SupportEntityTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 10, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Outbox_TracksAttemptsAndTruncatesErrors()
    {
        var message = IntegrationOutboxMessage.Create("BookingCreated", "{}", Now);

        message.RecordFailure(new string('e', IntegrationOutboxMessage.LastErrorMaxLength + 10));
        Assert.Equal(1, message.Attempts);
        Assert.Equal(IntegrationOutboxMessage.LastErrorMaxLength, message.LastError!.Length);
        Assert.Null(message.ProcessedAt);

        message.MarkProcessed(Now.AddMinutes(1));
        Assert.Equal(2, message.Attempts);
        Assert.Equal(Now.AddMinutes(1), message.ProcessedAt);
        Assert.Null(message.LastError);
    }

    [Fact]
    public void ReportMailDelivery_RetriesFailuresOnly_WithinTheAttempts()
    {
        var delivery = ReportMailDelivery.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), new DateOnly(2027, 2, 1));

        delivery.RecordFailure(Now, new string('e', ReportMailDelivery.LastErrorMaxLength + 10));
        Assert.Equal((ReportMailStatus.Failed, 1), (delivery.Status, delivery.Attempts));
        Assert.Equal(ReportMailDelivery.LastErrorMaxLength, delivery.LastError!.Length);
        Assert.False(delivery.IsRetryDue(Now.AddMinutes(29), 3, TimeSpan.FromMinutes(30)));
        Assert.True(delivery.IsRetryDue(Now.AddMinutes(30), 3, TimeSpan.FromMinutes(30)));
        Assert.False(delivery.IsRetryDue(Now.AddMinutes(30), 1, TimeSpan.FromMinutes(30)));

        delivery.MarkSent(Now.AddHours(1));
        Assert.Equal((ReportMailStatus.Sent, 2, Now.AddHours(1)), (delivery.Status, delivery.Attempts, delivery.SentAt));
        Assert.Null(delivery.LastError);
        Assert.False(delivery.IsRetryDue(Now.AddDays(1), 5, TimeSpan.Zero));

        var skipped = ReportMailDelivery.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), new DateOnly(2027, 2, 1));
        skipped.MarkSkipped(Now, "No address");
        Assert.Equal((ReportMailStatus.Skipped, 0), (skipped.Status, skipped.Attempts));
        Assert.False(skipped.IsRetryDue(Now.AddDays(1), 5, TimeSpan.Zero));

        Assert.Throws<DomainValidationException>(() => ReportMailDelivery.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), new DateOnly(2027, 2, 2)));
        Assert.ThrowsAny<DomainException>(() => ReportSubscription.Create(Guid.Empty, Guid.CreateVersion7()));
    }

    [Fact]
    public void AppSetting_Create_TrimsKeyAndSetsNormalizedKey()
    {
        var setting = AppSetting.Create(" Logging:RetentionDays ", "90", null, Now);

        Assert.Equal("Logging:RetentionDays", setting.Key);
        Assert.Equal("LOGGING:RETENTIONDAYS", setting.NormalizedKey);
        Assert.Equal(AppSetting.NormalizeKey("logging:retentiondays"), setting.NormalizedKey);
    }

    [Fact]
    public void AppSetting_SetValue_StampsModification()
    {
        var setting = AppSetting.Create("Logging:RetentionDays", "90", "System log retention", Now);

        setting.SetValue("30", Now.AddDays(1), @"DOMAIN\jdoe");

        Assert.Equal("30", setting.Value);
        Assert.Equal(Now.AddDays(1), setting.ModifiedAt);
        Assert.Equal(@"DOMAIN\jdoe", setting.ModifiedBy);
        Assert.Throws<DomainValidationException>(() => AppSetting.Create(" ", "1", null, Now));
    }
}
