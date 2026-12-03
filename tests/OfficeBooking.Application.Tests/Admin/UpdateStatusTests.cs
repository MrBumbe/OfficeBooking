using Microsoft.Extensions.Logging.Abstractions;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Updates;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Application.Tests.Admin;

/// <summary>Version and updater status (T35e): version comparison like the updater, Global Admin only, stale/newer hints.</summary>
public class UpdateStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("1.4.0", 1, 4, 0, null)]
    [InlineData("v2.10.3", 2, 10, 3, null)]
    [InlineData("1.5.0-rc.1", 1, 5, 0, "rc.1")]
    [InlineData("1.4.0+3f2a9c1d", 1, 4, 0, null)]
    [InlineData("0.0.0-dev", 0, 0, 0, "dev")]
    public void ReleaseVersion_Parses(string text, int major, int minor, int patch, string? pre) =>
        Assert.Equal(new ReleaseVersion(major, minor, patch, pre), ReleaseVersion.TryParse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.4")]
    [InlineData("1.4.0.0")]
    [InlineData("latest")]
    [InlineData("1.4.0-")]
    public void ReleaseVersion_RejectsOtherText(string? text) => Assert.Null(ReleaseVersion.TryParse(text));

    [Theory]
    [InlineData("1.10.0", "1.9.0")]
    [InlineData("1.5.0", "1.5.0-rc.2")]
    [InlineData("1.5.0-rc.10", "1.5.0-rc.2")]
    [InlineData("1.5.0-rc.1", "1.5.0-beta")]
    [InlineData("1.5.0-rc.1.1", "1.5.0-rc.1")]
    [InlineData("0.0.1", "0.0.0-dev")]
    public void ReleaseVersion_OrdersLikeTheUpdater(string newer, string older)
    {
        Assert.True(ReleaseVersion.TryParse(newer) > ReleaseVersion.TryParse(older));
        Assert.True(ReleaseVersion.TryParse(older) < ReleaseVersion.TryParse(newer));
        Assert.Equal(0, ReleaseVersion.TryParse(newer)!.CompareTo(ReleaseVersion.TryParse(newer + "+build")));
    }

    [Fact]
    public async Task GlobalAdmin_SeesStatus_NewerReleaseIsReported()
    {
        var read = Available(Status(latest: "1.5.0", installed: "1.4.0"));

        var result = await Service(globalAdmin: true, "1.4.0", read).GetAsync();

        Assert.True(result.Succeeded);
        Assert.Equal("1.4.0", result.Value!.RunningVersion);
        Assert.Equal("1.5.0", result.Value.NewerRelease!.Version);
        Assert.False(result.Value.IsStale);
        Assert.False(result.Value.InstalledVersionDiffers);
    }

    [Fact]
    public async Task OtherAdmins_AreForbidden_AndTheFileIsNotRead()
    {
        var source = new Source(Available(Status()));
        var service = new UpdateStatusService(new Scope(false), source, new FixedVersion("1.4.0"), new Clock(), NullLogger<UpdateStatusService>.Instance);

        var result = await service.GetAsync();

        Assert.Equal(AdminOutcome.Forbidden, result.Outcome);
        Assert.Equal(0, source.Reads);
    }

    [Theory]
    [InlineData("1.4.0", "1.4.0")]
    [InlineData("1.4.0", "1.3.9")] // the running app is newer than the last check (installed by hand)
    [InlineData("0.0.0-dev", "garbage")]
    public void NoNewerRelease_WhenTheLatestIsNotNewer(string running, string latest) =>
        Assert.Null(UpdateStatusService.Describe(new FixedVersion(running), Available(Status(latest: latest)), Now).NewerRelease);

    [Fact]
    public void Stale_OnlyWithAScheduledTask_AndAfterTwoMissedDays()
    {
        var fresh = Status(written: Now.AddHours(-30));
        var old = Status(written: Now.AddHours(-51));

        Assert.False(UpdateStatusService.Describe(new FixedVersion("1.4.0"), Available(fresh), Now).IsStale);
        Assert.True(UpdateStatusService.Describe(new FixedVersion("1.4.0"), Available(old), Now).IsStale);
        Assert.False(UpdateStatusService.Describe(new FixedVersion("1.4.0"), Available(old with { ScheduleTime = null }), Now).IsStale);
    }

    [Fact]
    public void InstalledVersionDiffers_WhenTheUpdaterSawAnotherVersion()
    {
        Assert.True(UpdateStatusService.Describe(new FixedVersion("1.4.1"), Available(Status(installed: "1.4.0")), Now).InstalledVersionDiffers);
        Assert.False(UpdateStatusService.Describe(new FixedVersion("1.4.0"), Available(Status(installed: "1.4.0")), Now).InstalledVersionDiffers);
        Assert.False(UpdateStatusService.Describe(new FixedVersion("1.4.0"), UpdaterStatusRead.NotConfigured, Now).InstalledVersionDiffers);
    }

    private static UpdaterStatus Status(string latest = "1.4.0", string installed = "1.4.0", DateTimeOffset? written = null) =>
        new(written ?? Now.AddHours(-6), installed, "MinorAndPatch", "03:00",
            new UpdaterRun(Now.AddHours(-6), UpdaterRun.UpToDate, installed, latest, null, null),
            new UpdaterLatestRelease(latest, Now.AddHours(-6), null), null);

    private static UpdaterStatusRead Available(UpdaterStatus status) => new(UpdaterStatusState.Available, status, "C:\\x\\update-status.json", null);

    private static UpdateStatusService Service(bool globalAdmin, string running, UpdaterStatusRead read) =>
        new(new Scope(globalAdmin), new Source(read), new FixedVersion(running), new Clock(), NullLogger<UpdateStatusService>.Instance);

    private sealed class Scope(bool globalAdmin) : IAccessScope
    {
        public bool IsGlobalAdmin { get; } = globalAdmin;

        public IReadOnlySet<Guid> AdministeredSiteIds { get; } = new HashSet<Guid>();

        public IReadOnlySet<Guid> ManagedSiteIds { get; } = new HashSet<Guid>();
    }

    private sealed class Source(UpdaterStatusRead read) : IUpdaterStatusSource
    {
        public int Reads { get; private set; }

        public Task<UpdaterStatusRead> ReadAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(read);
        }
    }

    private sealed class FixedVersion(string version) : IAppVersion
    {
        public string Version { get; } = version;

        public string? Commit => "3f2a9c1d0b7e";
    }

    private sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }
}
