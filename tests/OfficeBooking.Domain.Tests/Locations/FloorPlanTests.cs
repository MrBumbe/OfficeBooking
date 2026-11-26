using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Domain.Tests.Locations;

public class FloorPlanTests
{
    private static readonly string Hash = new('a', 64);

    private static FloorPlanImageInfo Image(string type = FloorPlanImageInfo.Png, int width = 800, int height = 600, int size = 1000, string? hash = null) =>
        new(type, width, height, size, hash ?? Hash, " plan.png ");

    [Fact]
    public void Create_StoresImageMetadata()
    {
        var floorId = Guid.CreateVersion7();

        var plan = FloorPlan.Create(floorId, Image(hash: new string('A', 64)));

        Assert.Equal(floorId, plan.FloorId);
        Assert.Equal(FloorPlanImageInfo.Png, plan.ImageContentType);
        Assert.Equal((800, 600, 1000), (plan.ImageWidth, plan.ImageHeight, plan.ImageSizeBytes));
        Assert.Equal(new string('a', 64), plan.ImageSha256); // lower case
        Assert.Equal("plan.png", plan.FileName);
        Assert.Equal(0, plan.LayoutVersion);
    }

    [Theory]
    [InlineData("image/svg+xml", 800, 600, 1000)]
    [InlineData("image/gif", 800, 600, 1000)]
    [InlineData(FloorPlanImageInfo.Png, 10, 600, 1000)]
    [InlineData(FloorPlanImageInfo.Png, 800, 20_000, 1000)]
    [InlineData(FloorPlanImageInfo.Png, 800, 600, 0)]
    [InlineData(FloorPlanImageInfo.Png, 800, 600, FloorPlan.MaxImageBytes + 1)]
    public void Create_RejectsInvalidImages(string type, int width, int height, int size)
    {
        Assert.Throws<DomainValidationException>(() => FloorPlan.Create(Guid.CreateVersion7(), Image(type, width, height, size)));
    }

    [Fact]
    public void Create_RejectsMalformedHash()
    {
        Assert.Throws<DomainValidationException>(() => FloorPlan.Create(Guid.CreateVersion7(), Image(hash: "not-a-hash")));
    }

    [Fact]
    public void MarkLayoutChanged_IncrementsVersion()
    {
        var plan = FloorPlan.Create(Guid.CreateVersion7(), Image());

        plan.MarkLayoutChanged();
        plan.MarkLayoutChanged();

        Assert.Equal(2, plan.LayoutVersion);
    }

    [Fact]
    public void Desk_Position_IsRoundedToFourDecimals()
    {
        var placement = FloorPlanDesk.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), 0.123456, 1);

        Assert.Equal(0.1235, placement.X);
        Assert.Equal(1, placement.Y);
    }

    [Theory]
    [InlineData(-0.01, 0.5)]
    [InlineData(0.5, 1.01)]
    [InlineData(double.NaN, 0.5)]
    [InlineData(0.5, double.PositiveInfinity)]
    public void Desk_PositionOutsideThePlan_Throws(double x, double y)
    {
        Assert.Throws<DomainValidationException>(() => FloorPlanDesk.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), x, y));
    }

    [Fact]
    public void Area_Rectangle_IsStored()
    {
        var shape = FloorPlanArea.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), 0.1, 0.2, 0.3, 0.4);

        Assert.Equal((0.1, 0.2, 0.3, 0.4), (shape.X, shape.Y, shape.Width, shape.Height));
    }

    [Theory]
    [InlineData(0.1, 0.1, 0.005, 0.5)] // too narrow
    [InlineData(0.8, 0.1, 0.3, 0.5)]   // beyond the right edge
    [InlineData(0.1, 0.7, 0.3, 0.5)]   // beyond the bottom edge
    public void Area_InvalidRectangle_Throws(double x, double y, double width, double height)
    {
        Assert.Throws<DomainValidationException>(() => FloorPlanArea.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), x, y, width, height));
    }

    [Fact]
    public void Image_RejectsEmptyData()
    {
        Assert.Throws<DomainValidationException>(() => FloorPlanImage.Create(Guid.CreateVersion7(), []));
    }
}
