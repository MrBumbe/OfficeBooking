using OfficeBooking.Application.Admin.Settings;

namespace OfficeBooking.Application.Tests.Admin;

/// <summary>System settings (T20): stored values are parsed strictly; anything invalid falls back to the default.</summary>
public class SystemSettingsTests
{
    [Theory]
    [InlineData("90", 90)]
    [InlineData("1", 1)]
    [InlineData("3650", 3650)]
    public void Parse_ValidWholeNumberInRange_ReturnsIt(string stored, int expected) =>
        Assert.Equal(expected, SystemSettingKeys.LogRetentionDays.Parse(stored));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("3651")]
    [InlineData("12.5")]
    public void Parse_InvalidOrOutOfRange_ReturnsNull(string? stored) =>
        Assert.Null(SystemSettingKeys.LogRetentionDays.Parse(stored));

    [Fact]
    public void AuditRetention_HasMinimumOf30Days()
    {
        Assert.Null(SystemSettingKeys.AuditRetentionDays.Parse("29"));
        Assert.Equal(30, SystemSettingKeys.AuditRetentionDays.Parse("30"));
    }

    [Fact]
    public void Defaults_MatchTheDocumentedValues()
    {
        Assert.Equal(new RetentionSettings(90, 31, 730, 90), RetentionSettings.Defaults);
    }

    [Fact]
    public void EveryDefinition_HasAFormField_AndKeysAreUnique()
    {
        var fields = SystemSettingKeys.All.Select(SystemSettingsInput.FieldOf).ToList();
        Assert.Equal(fields.Count, fields.Distinct().Count());
        Assert.Equal(SystemSettingKeys.All.Count, SystemSettingKeys.All.Select(d => d.Key.ToUpperInvariant()).Distinct().Count());
        Assert.All(SystemSettingKeys.All, d => Assert.InRange(d.DefaultValue, d.Min, d.Max));
    }
}
