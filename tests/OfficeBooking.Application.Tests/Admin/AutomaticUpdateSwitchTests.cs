using OfficeBooking.Application.Admin.Updates;
using OfficeBooking.Domain.Settings;

namespace OfficeBooking.Application.Tests.Admin;

/// <summary>
/// The Global Admin switch for automatic updates (T35f, ADR-065): stored value rule (same as the updater's
/// Get-AppSwitchAllows) and the server ceiling read from the updater's status file.
/// </summary>
public class AutomaticUpdateSwitchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NormalizedKey_IsWhatTheUpdaterQueries() =>
        Assert.Equal(AutomaticUpdateSetting.NormalizedKey, AppSetting.NormalizeKey(AutomaticUpdateSetting.Key));

    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData(" true ", true)]
    [InlineData("false", false)]
    [InlineData("", false)]
    [InlineData("yes", false)]
    public void StoredValue_AllowsOnlyWithoutRowOrTrue(string? stored, bool allows) =>
        Assert.Equal(allows, AutomaticUpdateSetting.Allows(stored));

    [Theory]
    [InlineData("MinorAndPatch", "03:00", ServerUpdatePermission.Allowed)]
    [InlineData("PatchOnly", "03:00", ServerUpdatePermission.Allowed)]
    [InlineData(null, "03:00", ServerUpdatePermission.Allowed)]
    [InlineData("CheckOnly", "03:00", ServerUpdatePermission.TurnedOff)]
    [InlineData("Off", "03:00", ServerUpdatePermission.TurnedOff)]
    [InlineData("Off", null, ServerUpdatePermission.TurnedOff)]
    [InlineData("SomethingNew", "03:00", ServerUpdatePermission.TurnedOff)]
    [InlineData("MinorAndPatch", null, ServerUpdatePermission.NotScheduled)]
    public void ServerPermission_FromTheStatusFile(string? policy, string? schedule, ServerUpdatePermission expected)
    {
        var status = new UpdaterStatus(Now, "1.4.0", policy, schedule, null, null, null);

        Assert.Equal(expected, AutomaticUpdateSwitchService.ServerPermission(new UpdaterStatusRead(UpdaterStatusState.Available, status, "x", null)));
    }

    [Theory]
    [InlineData(UpdaterStatusState.NotConfigured)]
    [InlineData(UpdaterStatusState.Missing)]
    [InlineData(UpdaterStatusState.Unreadable)]
    public void ServerPermission_IsUnknownWithoutAReadableFile(UpdaterStatusState state) =>
        Assert.Equal(ServerUpdatePermission.Unknown, AutomaticUpdateSwitchService.ServerPermission(new UpdaterStatusRead(state, null, null, null)));

    [Theory]
    [InlineData(true, ServerUpdatePermission.Allowed, true, true)]
    [InlineData(false, ServerUpdatePermission.Allowed, true, false)]
    [InlineData(true, ServerUpdatePermission.Unknown, true, false)]
    [InlineData(true, ServerUpdatePermission.TurnedOff, false, false)]
    [InlineData(false, ServerUpdatePermission.NotScheduled, false, false)]
    public void Details_CanEnableOnlyWithinTheCeiling(bool enabled, ServerUpdatePermission server, bool canEnable, bool installs)
    {
        var details = new AutomaticUpdateSwitchDetails(enabled, true, Now, "DOMAIN\\jdoe", "1", server);

        Assert.Equal((canEnable, installs), (details.CanEnable, details.InstallsAutomatically));
    }
}
