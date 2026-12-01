using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Common.Email;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Reports;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Reports;

/// <summary>
/// Monthly report e-mail (T30, ADR-056): opt-in per site (allowed + forbidden), sending on the first open day at the send
/// time for the month before, one e-mail per recipient with links only, once per month, retries, and links left out when
/// the recipient may no longer open the report or has no address.
/// </summary>
/// <remarks>
/// The database is shared: other tests' subscriptions can be due at the same fake time, so assertions look at this test's
/// recipients and sites only.
/// </remarks>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class ReportMailServiceTests(PostgresWebApplicationFactory factory)
{
    /// <summary>Monday 1 March 2027, 07:30 in Stockholm (CET) – 30 minutes after the send time.</summary>
    private static readonly DateTimeOffset FirstOpenDay = new(2027, 3, 1, 6, 30, 0, TimeSpan.Zero);

    private static readonly DateOnly February = new(2027, 2, 1);

    private static readonly BookingPolicySettings Weekdays = new(
        BookingModes.All, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0),
        MaxDaysAhead: 365, MaxDuration: null, MaxActiveBookingsPerUser: null, AllowWeekends: false, CancellationCutoff: null);

    private readonly FakeClock _clock = new(FirstOpenDay);

    private readonly RecordingEmailSender _sender = new();

    [Fact]
    public async Task OnTheFirstOpenDay_SendsOneEmailWithALinkToLastMonth_Once()
    {
        var world = await ArrangeAsync();
        await SubscribeAsync(world.Manager, world.Site.Id);

        var first = await RunAsync();
        await RunAsync();

        var mail = Assert.Single(_sender.To(world.Manager));
        Assert.Contains($"https://booking.company.example/ob/Admin/Reports/View?site={world.Site.Id:D}&month=2027-02", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains(world.Site.Name, mail.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("February 2027", mail.Subject, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Admin.DisplayName, mail.TextBody, StringComparison.Ordinal); // a link, no data
        Assert.True(first.Sent >= 1);

        var delivery = Assert.Single(await DeliveriesAsync(world.Manager));
        Assert.Equal((world.Site.Id, February, ReportMailStatus.Sent, 1), (delivery.SiteId, delivery.Month, delivery.Status, delivery.Attempts));
        Assert.Equal(FirstOpenDay, delivery.SentAt);
    }

    [Fact]
    public async Task BeforeTheSendTime_OnAWeekend_OrAfterTheCatchUpWindow_NothingIsSent()
    {
        var world = await ArrangeAsync();
        await SubscribeAsync(world.Manager, world.Site.Id);

        _clock.UtcNow = new DateTimeOffset(2027, 3, 1, 5, 50, 0, TimeSpan.Zero); // 06:50 local
        await RunAsync();
        _clock.UtcNow = new DateTimeOffset(2027, 5, 1, 8, 0, 0, TimeSpan.Zero); // Saturday 1 May – first open day is Monday 3 May
        await RunAsync();
        _clock.UtcNow = new DateTimeOffset(2027, 3, 3, 6, 0, 0, TimeSpan.Zero); // two days after the send time
        await RunAsync();

        Assert.Empty(_sender.To(world.Manager));
        Assert.Empty(await DeliveriesAsync(world.Manager));

        _clock.UtcNow = new DateTimeOffset(2027, 5, 3, 5, 5, 0, TimeSpan.Zero); // Monday 3 May 07:05 CEST
        await RunAsync();
        var mail = Assert.Single(_sender.To(world.Manager));
        Assert.Contains("month=2027-04", mail.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SeveralSites_GoInOneEmail()
    {
        var world = await ArrangeAsync();
        await SubscribeAsync(world.Admin, world.Site.Id);
        await SubscribeAsync(world.Admin, world.OtherSite.Id);

        await RunAsync();

        var mail = Assert.Single(_sender.To(world.Admin));
        Assert.Contains($"site={world.Site.Id:D}", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains($"site={world.OtherSite.Id:D}", mail.TextBody, StringComparison.Ordinal);
        Assert.Equal(2, (await DeliveriesAsync(world.Admin)).Count(d => d.Status == ReportMailStatus.Sent));
    }

    [Fact]
    public async Task ARecipientWhoLostTheRight_OrHasNoAddress_GetsNothing()
    {
        var world = await ArrangeAsync();
        await SubscribeAsync(world.Admin, world.Site.Id);
        await SubscribeAsync(world.Admin, world.OtherSite.Id);
        await SubscribeAsync(world.Manager, world.Site.Id);
        await SubscribeAsync(world.NoAddress, world.Site.Id);
        {
            // The admin loses the other site, the manager loses everything (subscriptions stay, rights are checked at send time).
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            db.UserRoleAssignments.RemoveRange(await db.UserRoleAssignments
                .Where(a => a.UserId == world.Manager.Id || (a.UserId == world.Admin.Id && a.SiteId == world.OtherSite.Id))
                .ToListAsync());
            await db.SaveChangesAsync();
        }

        await RunAsync();

        var mail = Assert.Single(_sender.To(world.Admin));
        Assert.Contains($"site={world.Site.Id:D}", mail.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain(world.OtherSite.Id.ToString("D"), mail.TextBody, StringComparison.Ordinal);
        Assert.Empty(_sender.To(world.Manager));
        Assert.DoesNotContain(_sender.Messages, m => m.ToName == world.NoAddress.DisplayName);

        var adminOther = Assert.Single(await DeliveriesAsync(world.Admin), d => d.SiteId == world.OtherSite.Id);
        Assert.Equal((ReportMailStatus.Skipped, ReportMailService.NotAllowed), (adminOther.Status, adminOther.LastError));
        Assert.Equal(ReportMailStatus.Skipped, Assert.Single(await DeliveriesAsync(world.Manager)).Status);
        var noAddress = Assert.Single(await DeliveriesAsync(world.NoAddress));
        Assert.Equal((ReportMailStatus.Skipped, ReportMailService.NoAddress), (noAddress.Status, noAddress.LastError));

        await RunAsync(); // skipped links are final for the month
        Assert.Single(_sender.To(world.Admin));
    }

    [Fact]
    public async Task AFailedSend_IsRetriedAfterTheDelay_UntilTheAttemptsRunOut()
    {
        var world = await ArrangeAsync();
        await SubscribeAsync(world.Manager, world.Site.Id);
        _sender.FailFor(world.Manager.Email!, times: 1);

        await RunAsync();
        var failed = Assert.Single(await DeliveriesAsync(world.Manager));
        Assert.Equal((ReportMailStatus.Failed, 1), (failed.Status, failed.Attempts));
        Assert.Contains("SMTP down", failed.LastError, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Manager.Email!, failed.LastError, StringComparison.OrdinalIgnoreCase);

        await RunAsync(); // too early for a retry
        Assert.Equal(1, Assert.Single(await DeliveriesAsync(world.Manager)).Attempts);

        _clock.UtcNow = FirstOpenDay.AddMinutes(31);
        await RunAsync();

        Assert.Single(_sender.To(world.Manager));
        var sent = Assert.Single(await DeliveriesAsync(world.Manager));
        Assert.Equal((ReportMailStatus.Sent, 2), (sent.Status, sent.Attempts));

        // A recipient whose attempts are used up is not tried again.
        await SubscribeAsync(world.Admin, world.Site.Id);
        _sender.FailFor(world.Admin.Email!, times: 10);
        var options = Options(maxAttempts: 2, retryDelay: TimeSpan.Zero);
        await RunAsync(options);
        await RunAsync(options);
        await RunAsync(options);
        Assert.Equal(2, _sender.FailedAttempts(world.Admin.Email!));
        var exhausted = Assert.Single(await DeliveriesAsync(world.Admin));
        Assert.Equal((ReportMailStatus.Failed, 2), (exhausted.Status, exhausted.Attempts));
    }

    [Fact]
    public async Task Subscriptions_OnlyForReportSites_AndAudited()
    {
        var world = await ArrangeAsync();

        await using (var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            var service = manager.Resolve<IReportSubscriptionService>();
            var before = await service.GetAsync();
            Assert.Equal([(world.Site.Id, false)], before.Sites.Select(s => (s.SiteId, s.Subscribed)));
            Assert.Equal(world.Manager.Email, before.Email);
            Assert.False(before.SendingEnabled); // off in the test configuration

            Assert.Equal(AdminOutcome.Forbidden, (await service.SaveAsync([world.Site.Id, world.OtherSite.Id])).Outcome); // tampered
            Assert.True((await service.SaveAsync([world.Site.Id])).Succeeded);
            Assert.True((await service.GetAsync()).Sites.Single().Subscribed);
            Assert.True((await service.SaveAsync([world.Site.Id])).Succeeded); // unchanged – no duplicate
        }

        await using (var member = Act(world.NoAddress))
        {
            var service = member.Resolve<IReportSubscriptionService>();
            Assert.Empty((await service.GetAsync()).Sites);
            Assert.Null((await service.GetAsync()).Email);
            Assert.Equal(AdminOutcome.Forbidden, (await service.SaveAsync([world.Site.Id])).Outcome);
            Assert.True((await service.SaveAsync([])).Succeeded);
        }

        var (scope, db) = factory.CreateDbContext();
        await using (scope)
        {
            var subscription = await db.ReportSubscriptions.AsNoTracking().SingleAsync(s => s.UserId == world.Manager.Id);
            Assert.Equal(world.Site.Id, subscription.SiteId);
            Assert.False(await db.ReportSubscriptions.AnyAsync(s => s.UserId == world.NoAddress.Id));
            var entry = await db.AuditEntries.AsNoTracking()
                .SingleAsync(e => e.EntityType == nameof(ReportSubscription) && e.EntityId == subscription.Id.ToString());
            Assert.Equal((AuditActions.Created, world.Site.Id, world.Manager.Id), (entry.Action, entry.SiteId, entry.UserId));
            using var values = JsonDocument.Parse(entry.NewValues!);
            Assert.Equal(world.Site.Id, values.RootElement.GetProperty("SiteId").GetGuid());
        }

        await using (var manager = Act(world.Manager, BookingActor.ManagerOf(world.Site.Id)))
        {
            Assert.True((await manager.Resolve<IReportSubscriptionService>().SaveAsync([])).Succeeded);
        }

        var (scope2, db2) = factory.CreateDbContext();
        await using (scope2)
        {
            Assert.False(await db2.ReportSubscriptions.AnyAsync(s => s.UserId == world.Manager.Id));
            Assert.True(await db2.AuditEntries.AnyAsync(e => e.EntityType == nameof(ReportSubscription) && e.Action == AuditActions.Deleted && e.UserId == world.Manager.Id));
        }
    }

    private sealed record World(Site Site, Site OtherSite, User Manager, User Admin, User NoAddress);

    /// <summary>Two sites (weekdays only); a Site Manager of the first, a Site Admin of both, and a user without e-mail address.</summary>
    private async Task<World> ArrangeAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, _) = TestData.AddSiteWithDesks(db, 1);
        var (otherSite, _, _) = TestData.AddSiteWithDesks(db, 1);
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(site.Id, Weekdays));
        db.BookingPolicies.Add(BookingPolicy.CreateForSite(otherSite.Id, Weekdays));

        User Add(bool withAddress)
        {
            var user = TestData.AddUser(db);
            var name = "Mail " + TestData.UniqueSuffix();
            user.UpdateFromDirectory(user.DomainUsername, name, withAddress ? name.Replace(' ', '.').ToLowerInvariant() + "@company.example" : null, null, FirstOpenDay);
            return user;
        }

        var (manager, admin, noAddress) = (Add(true), Add(true), Add(false));
        db.UserRoleAssignments.AddRange(
            UserRoleAssignment.GrantSiteManager(manager.Id, site.Id),
            UserRoleAssignment.GrantSiteAdmin(admin.Id, site.Id),
            UserRoleAssignment.GrantSiteAdmin(admin.Id, otherSite.Id),
            UserRoleAssignment.GrantSiteManager(noAddress.Id, site.Id));
        await db.SaveChangesAsync();
        return new World(site, otherSite, manager, admin, noAddress);
    }

    private async Task SubscribeAsync(User user, Guid siteId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        db.ReportSubscriptions.Add(ReportSubscription.Create(user.Id, siteId));
        await db.SaveChangesAsync();
    }

    private async Task<List<ReportMailDelivery>> DeliveriesAsync(User user)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.ReportMailDeliveries.AsNoTracking().Where(d => d.UserId == user.Id).ToListAsync();
    }

    private static IOptions<ReportMailOptions> Options(int maxAttempts = 5, TimeSpan? retryDelay = null) =>
        Microsoft.Extensions.Options.Options.Create(new ReportMailOptions
        {
            Enabled = true,
            BaseUrl = "https://booking.company.example/ob",
            MaxAttempts = maxAttempts,
            RetryDelay = retryDelay ?? TimeSpan.FromMinutes(30),
        });

    private async Task<ReportMailRunResult> RunAsync(IOptions<ReportMailOptions>? options = null)
    {
        var scope = factory.Services.CreateAsyncScope();
        await using var _ = scope;
        var service = ActivatorUtilities.CreateInstance<ReportMailService>(scope.ServiceProvider, _clock, _sender, options ?? Options());
        return await service.RunAsync();
    }

    private BookingActor Act(User user, params System.Security.Claims.Claim[] roles) => BookingActor.Act(factory, user, _clock, roles);

    /// <summary>Records sent messages; fails a number of times per address on request.</summary>
    private sealed class RecordingEmailSender : IEmailSender
    {
        private readonly Dictionary<string, int> _failures = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _failed = new(StringComparer.OrdinalIgnoreCase);

        public List<EmailMessage> Messages { get; } = [];

        public void FailFor(string address, int times) => _failures[address] = times;

        public int FailedAttempts(string address) => _failed.GetValueOrDefault(address);

        public IEnumerable<EmailMessage> To(User user) => Messages.Where(m => string.Equals(m.ToAddress, user.Email, StringComparison.OrdinalIgnoreCase));

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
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
}
