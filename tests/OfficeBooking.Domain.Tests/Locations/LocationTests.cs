using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Domain.Tests.Locations;

public class LocationTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 10, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Site_Create_NormalizesValues()
    {
        var site = Site.Create("  Site Alpha ", " alpha ", "Europe/Stockholm", "  ");

        Assert.Equal("Site Alpha", site.Name);
        Assert.Equal("ALPHA", site.Code);
        Assert.Null(site.Address);
        Assert.True(site.IsActive);
        Assert.Equal("Europe/Stockholm", site.GetTimeZone().Id);
    }

    [Fact]
    public void Site_ShowBookedBy_DefaultsToOn_AndCanBeTurnedOff()
    {
        var site = Site.Create("Site Alpha", "ALPHA", "Europe/Stockholm");
        Assert.True(site.ShowBookedBy);

        site.SetShowBookedBy(false);

        Assert.False(site.ShowBookedBy);
    }

    [Fact]
    public void Site_ShowDeskLabelsOnPlan_DefaultsToOff_AndCanBeTurnedOn()
    {
        var site = Site.Create("Site Alpha", "ALPHA", "Europe/Stockholm");
        Assert.False(site.ShowDeskLabelsOnPlan);

        site.SetShowDeskLabelsOnPlan(true);

        Assert.True(site.ShowDeskLabelsOnPlan);
    }

    [Fact]
    public void Site_PlanDeskFill_DefaultsToTranslucent_RejectsUnknownValues()
    {
        var site = Site.Create("Site Alpha", "ALPHA", "Europe/Stockholm");
        Assert.Equal(PlanDeskFill.Translucent, site.PlanDeskFill);

        site.SetPlanDeskFill(PlanDeskFill.Solid);

        Assert.Equal(PlanDeskFill.Solid, site.PlanDeskFill);
        Assert.Throws<DomainValidationException>(() => site.SetPlanDeskFill((PlanDeskFill)7));
        Assert.Equal(PlanDeskFill.Solid, site.PlanDeskFill);
    }

    [Theory]
    [InlineData("Not/AZone")]
    [InlineData("W. Europe Standard Time")] // Windows id – IANA required
    [InlineData("")]
    public void Site_InvalidTimeZone_Throws(string timeZoneId)
    {
        Assert.Throws<DomainValidationException>(() => Site.Create("Site Alpha", "ALPHA", timeZoneId));
    }

    [Fact]
    public void Site_TooLongName_Throws()
    {
        var ex = Assert.Throws<DomainValidationException>(
            () => Site.Create(new string('x', Site.NameMaxLength + 1), "ALPHA", "Europe/Stockholm"));
        Assert.Equal("Name.TooLong", ex.Code);
    }

    [Fact]
    public void Code_WithWhitespace_Throws()
    {
        Assert.Throws<DomainValidationException>(() => Site.Create("Site Alpha", "AL PHA", "Europe/Stockholm"));
    }

    [Fact]
    public void Hierarchy_Create_RequiresParentAndName()
    {
        Assert.Throws<DomainValidationException>(() => Building.Create(Guid.Empty, "Main Office"));
        Assert.Throws<DomainValidationException>(() => Floor.Create(Guid.NewGuid(), " "));

        var area = Area.Create(Guid.NewGuid(), "Engineering", sortOrder: 3);
        Assert.Equal("Engineering", area.Name);
        Assert.Equal(3, area.SortOrder);
    }

    [Fact]
    public void Desk_Create_Defaults()
    {
        var desk = Desk.Create(Guid.NewGuid(), Guid.NewGuid(), "a12");

        Assert.Equal("A12", desk.Code);
        Assert.Equal(ResourceType.Desk, desk.ResourceType);
        Assert.Equal(1, desk.Capacity);
        Assert.True(desk.CanBeBooked);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Desk.MaxCapacity + 1)]
    public void Desk_InvalidCapacity_Throws(int capacity)
    {
        Assert.Throws<DomainValidationException>(() => Desk.Create(Guid.NewGuid(), Guid.NewGuid(), "A1", capacity: capacity));
    }

    [Fact]
    public void Desk_UndefinedResourceType_Throws()
    {
        Assert.Throws<DomainValidationException>(() => Desk.Create(Guid.NewGuid(), Guid.NewGuid(), "A1", resourceType: (ResourceType)99));
    }

    [Fact]
    public void Desk_NotBookableOrInactive_CannotBeBooked()
    {
        var desk = Desk.Create(Guid.NewGuid(), Guid.NewGuid(), "A1");

        desk.SetBookable(false);
        Assert.False(desk.CanBeBooked);

        desk.SetBookable(true);
        desk.Deactivate(Now);
        Assert.False(desk.CanBeBooked);
    }

    [Fact]
    public void Deactivate_IsIdempotent_AndReactivateClears()
    {
        var site = Site.Create("Site Alpha", "ALPHA", "Europe/Stockholm");

        site.Deactivate(Now);
        site.Deactivate(Now.AddDays(1));

        Assert.False(site.IsActive);
        Assert.Equal(Now, site.DeactivatedAt);

        site.Reactivate();
        Assert.True(site.IsActive);
        Assert.Null(site.DeactivatedAt);
    }
}
