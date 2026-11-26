using OfficeBooking.Domain.Auditing;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Formatting helpers of the audit viewer (T19) – no database.</summary>
public class AuditDisplayTests
{
    [Theory]
    [InlineData("2026-11-30T07:00:00+00:00", "2026-11-30 07:00:00 UTC")]
    [InlineData("2026-11-30T08:00:00+01:00", "2026-11-30 07:00:00 UTC")]
    [InlineData("2026-11-30T07:00:00.1234567Z", "2026-11-30 07:00:00 UTC")]
    [InlineData("2026-11-30T07:00:00", "2026-11-30T07:00:00")] // no offset: shown as stored
    [InlineData("08:00:00", "08:00:00")]
    [InlineData("D01", "D01")]
    [InlineData("true", "true")]
    [InlineData(null, "null")]
    public void FormatValue_ConvertsTimestampsToUtc_KeepsOtherValues(string? value, string expected)
    {
        Assert.Equal(expected, AuditDisplay.FormatValue(value));
    }

    [Fact]
    public void FormatValue_ShortensVeryLongValues()
    {
        var formatted = AuditDisplay.FormatValue(new string('x', AuditDisplay.MaxValueLength + 10));

        Assert.Equal(AuditDisplay.MaxValueLength + 1, formatted.Length);
        Assert.EndsWith("…", formatted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("D01", "0198f3c2-1111-7000-8000-000000000001", "D01")]
    [InlineData(null, "0198f3c2-1111-7000-8000-000000000001", "0198f3c2…")]
    [InlineData(null, "Logging:RetentionDays", "Logging:RetentionDays")]
    public void EntityLabel_FallsBackToAShortId(string? label, string entityId, string expected)
    {
        Assert.Equal(expected, AuditDisplay.EntityLabel(label, entityId));
    }

    [Fact]
    public void PropertySummary_ListsUpToFourNames()
    {
        Assert.Equal("A, B", AuditDisplay.PropertySummary(["A", "B"]));
        Assert.Equal("A, B, C, D +2", AuditDisplay.PropertySummary(["A", "B", "C", "D", "E", "F"]));
    }

    [Theory]
    [InlineData(AuditActions.Created, "ob-action-created")]
    [InlineData(AuditActions.Deleted, "ob-action-deleted")]
    [InlineData(AuditActions.BookingCancelled, "ob-action-cancelled")]
    [InlineData(AuditActions.BookingRescheduled, "ob-action-modified")]
    public void ActionClass_MapsActionsToBadgeColours(string action, string expected)
    {
        Assert.Contains(expected, AuditDisplay.ActionClass(action), StringComparison.Ordinal);
    }
}
