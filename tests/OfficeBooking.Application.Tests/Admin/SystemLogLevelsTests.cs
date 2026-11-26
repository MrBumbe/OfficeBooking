using OfficeBooking.Application.Admin.Logs;

namespace OfficeBooking.Application.Tests.Admin;

public class SystemLogLevelsTests
{
    [Theory]
    [InlineData("Warning", new[] { "Warning", "Error", "Critical" })]
    [InlineData(" error ", new[] { "Error", "Critical" })]
    [InlineData("CRITICAL", new[] { "Critical" })]
    [InlineData("Debug", new[] { "Debug", "Information", "Warning", "Error", "Critical" })]
    public void AtLeast_ReturnsTheLevelAndMoreSevereOnes(string level, string[] expected)
    {
        Assert.Equal(expected, SystemLogLevels.AtLeast(level));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Trace")] // lowest level = no filter
    [InlineData("Fatal")] // Serilog name, stored as Critical
    [InlineData("loud")]
    public void AtLeast_NoFilterForEmptyLowestOrUnknownLevels(string? level)
    {
        Assert.Null(SystemLogLevels.AtLeast(level));
    }

    [Theory]
    [InlineData("warning", "Warning")]
    [InlineData(" INFORMATION ", "Information")]
    [InlineData("nope", null)]
    [InlineData(null, null)]
    public void Normalize_ReturnsTheStoredSpelling(string? level, string? expected)
    {
        Assert.Equal(expected, SystemLogLevels.Normalize(level));
    }
}
