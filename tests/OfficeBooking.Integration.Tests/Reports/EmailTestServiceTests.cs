using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Admin.Settings;
using OfficeBooking.Application.Common.Email;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Reports;

/// <summary>
/// "Send test e-mail" for Global Admins (T30b, ADR-056): goes to the admin's own address only, holds no data, reports
/// SMTP errors and missing configuration, and is forbidden for everyone else.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class EmailTestServiceTests(PostgresWebApplicationFactory factory)
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2027, 3, 1, 9, 0, 0, TimeSpan.Zero));

    private readonly RecordingEmailSender _sender = new();

    [Fact]
    public async Task GlobalAdmin_GetsATestEmail_AtTheirOwnAddress()
    {
        var admin = await AddUserAsync(withAddress: true);
        await using var actor = Act(admin, BookingActor.GlobalAdmin());
        var service = Service(actor);

        var status = await service.GetStatusAsync();
        var result = await service.SendTestAsync();

        Assert.True(status.Value!.CanSendTest);
        Assert.Equal(admin.Email, status.Value.RecipientAddress);
        Assert.True(result.Succeeded);
        var mail = Assert.Single(_sender.Messages);
        Assert.Equal((admin.Email, admin.DisplayName), (mail.ToAddress, mail.ToName));
        Assert.Contains("test e-mail", mail.Subject, StringComparison.Ordinal);
        Assert.Contains("2027-03-01 09:00 UTC", mail.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoAddress_NotConfigured_OrSmtpError_AreReported()
    {
        var withoutAddress = await AddUserAsync(withAddress: false);
        await using (var actor = Act(withoutAddress, BookingActor.GlobalAdmin()))
        {
            var result = await Service(actor).SendTestAsync();
            Assert.Equal(AdminOutcome.Invalid, result.Outcome);
            Assert.Contains("no e-mail address", result.Errors[EmailTestService.ErrorField], StringComparison.Ordinal);
            Assert.False((await Service(actor).GetStatusAsync()).Value!.CanSendTest);
        }

        var admin = await AddUserAsync(withAddress: true);
        await using (var actor = Act(admin, BookingActor.GlobalAdmin()))
        {
            _sender.FailFor(admin.Email!, times: 1);
            var failed = await Service(actor).SendTestAsync();
            Assert.Equal(AdminOutcome.Invalid, failed.Outcome);
            Assert.Contains("SMTP down", failed.Errors[EmailTestService.ErrorField], StringComparison.Ordinal);

            _sender.Status = new EmailSenderStatus(null, null, ["'Smtp:Host' is required to send e-mail."]);
            var notConfigured = await Service(actor).SendTestAsync();
            Assert.Equal(AdminOutcome.Invalid, notConfigured.Outcome);
            Assert.Contains("Smtp:Host", notConfigured.Errors[EmailTestService.ErrorField], StringComparison.Ordinal);
        }

        Assert.Empty(_sender.Messages);
    }

    [Fact]
    public async Task OthersThanGlobalAdmins_AreForbidden()
    {
        var user = await AddUserAsync(withAddress: true);
        await using var actor = Act(user, BookingActor.AdminOf(Guid.CreateVersion7()));
        var service = Service(actor);

        Assert.Equal(AdminOutcome.Forbidden, (await service.GetStatusAsync()).Outcome);
        Assert.Equal(AdminOutcome.Forbidden, (await service.SendTestAsync()).Outcome);
        Assert.Empty(_sender.Messages);
    }

    private EmailTestService Service(BookingActor actor) =>
        actor.Create<EmailTestService>(_sender, Options.Create(new ReportMailOptions()));

    private async Task<User> AddUserAsync(bool withAddress)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = TestData.AddUser(db);
        var name = "Smtp " + TestData.UniqueSuffix();
        user.UpdateFromDirectory(user.DomainUsername, name, withAddress ? name.Replace(' ', '.').ToLowerInvariant() + "@company.example" : null, null, _clock.UtcNow);
        await db.SaveChangesAsync();
        return user;
    }

    private BookingActor Act(User user, params System.Security.Claims.Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);
}
