using OfficeBooking.Application.Admin.Audit;
using OfficeBooking.Domain.Auditing;

namespace OfficeBooking.Application.Tests.Admin;

public class AuditValuesTests
{
    [Fact]
    public void Compare_Update_PairsOldAndNewValuesPerProperty()
    {
        var changes = AuditValues.Compare("""{"Code": "D01", "Name": null}""", """{"Code": "D02", "Name": "Window"}""");

        Assert.Equal(["Code", "Name"], changes.Select(c => c.Property));
        Assert.Equal(new AuditValueChange("Code", true, "D01", true, "D02"), changes[0]);
        Assert.Equal(new AuditValueChange("Name", true, null, true, "Window"), changes[1]);
        Assert.All(changes, c => Assert.True(c.IsChanged));
    }

    [Fact]
    public void Compare_Created_HasOnlyNewValues_NonStringsAsRawJson()
    {
        var changes = AuditValues.Compare(null, """{"Capacity": 2, "IsBookable": true, "StartUtc": "2026-11-30T07:00:00+00:00", "Extra": {"a": 1}}""");

        Assert.All(changes, c => Assert.False(c.HasOld));
        Assert.All(changes, c => Assert.False(c.IsChanged));
        Assert.Equal(["2", "true", "2026-11-30T07:00:00+00:00", """{"a": 1}"""], changes.Select(c => c.NewValue));
    }

    [Fact]
    public void Compare_Deleted_HasOnlyOldValues()
    {
        var change = Assert.Single(AuditValues.Compare("""{"GroupName": "OB-Alpha"}""", null));

        Assert.True(change.HasOld);
        Assert.False(change.HasNew);
        Assert.Equal("OB-Alpha", change.OldValue);
    }

    [Fact]
    public void Compare_PropertiesOnlyInNewValues_FollowTheOldOnes()
    {
        var changes = AuditValues.Compare("""{"B": "1"}""", """{"A": "x", "B": "2"}""");

        Assert.Equal(["B", "A"], changes.Select(c => c.Property));
        Assert.False(changes[1].HasOld);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("\"text\"")]
    [InlineData("")]
    public void Compare_InvalidOrNonObjectJson_IsTreatedAsEmpty(string json)
    {
        Assert.Empty(AuditValues.Compare(json, json));
    }

    [Fact]
    public void PropertyNames_AreDistinct_OldFirst()
    {
        Assert.Equal(["Code", "Name"], AuditValues.PropertyNames("""{"Code": "a"}""", """{"Code": "b", "Name": "c"}"""));
    }

    [Theory]
    [InlineData(null, """{"Code": "D07", "Name": "Window"}""", "D07")]
    [InlineData("""{"Name": "Old area"}""", null, "Old area")]
    [InlineData("""{"GroupName": "OB-Admins"}""", null, "OB-Admins")]
    [InlineData("""{"Code": "OLD"}""", """{"Code": "NEW"}""", "NEW")]
    [InlineData("""{"Capacity": 2}""", null, null)]
    [InlineData("""{"Name": "  "}""", null, null)]
    public void StoredLabel_PrefersNewValuesAndNamingProperties(string? oldJson, string? newJson, string? expected)
    {
        Assert.Equal(expected, AuditValues.StoredLabel(oldJson, newJson));
    }

    [Fact]
    public void EntityTypes_AreTheAuditedDomainClasses()
    {
        Assert.Contains("Desk", AuditEntityTypes.All);
        Assert.Contains("Booking", AuditEntityTypes.All);
        Assert.Contains("User", AuditEntityTypes.All); // partially audited
        Assert.Contains("AppSetting", AuditEntityTypes.All);
        Assert.DoesNotContain("AuditEntry", AuditEntityTypes.All);
        Assert.DoesNotContain("SystemLog", AuditEntityTypes.All);
        Assert.Equal(AuditEntityTypes.All.Order(StringComparer.Ordinal), AuditEntityTypes.All);
    }

    [Theory]
    [InlineData(" desk ", "Desk")]
    [InlineData("FLOORPLANDESK", "FloorPlanDesk")]
    [InlineData("Spaceship", null)]
    [InlineData(null, null)]
    public void EntityTypes_Normalize(string? input, string? expected)
    {
        Assert.Equal(expected, AuditEntityTypes.Normalize(input));
    }

    [Theory]
    [InlineData("bookingcancelled", AuditActions.BookingCancelled)]
    [InlineData(" Created ", AuditActions.Created)]
    [InlineData("Exploded", null)]
    public void ActionNames_Normalize(string input, string? expected)
    {
        Assert.Equal(expected, AuditActionNames.Normalize(input));
    }

    [Theory]
    [InlineData("FloorPlanDesk", "Floor plan desk")]
    [InlineData("Desk", "Desk")]
    [InlineData("BookingRescheduled", "Booking rescheduled")]
    public void DisplayNames_AreHumanized(string name, string expected)
    {
        Assert.Equal(expected, AuditEntityTypes.DisplayName(name));
    }
}
