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

    // ---- desk shapes (T17g) ----------------------------------------------------------------------------------------

    [Fact]
    public void Desk_WithoutShape_IsADot()
    {
        var placement = FloorPlanDesk.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), 0.5, 0.5);

        Assert.False(placement.HasShape);
        Assert.Equal((null, null, 0d), (placement.Width, placement.Height, placement.Rotation));
    }

    [Fact]
    public void Desk_SetShape_StoresRoundedSizeAndRotation()
    {
        var placement = FloorPlanDesk.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), 0.5, 0.5);

        placement.SetShape(0.041234, 0.02, 92.34);

        Assert.True(placement.HasShape);
        Assert.Equal((0.0412, 0.02, 92.3), (placement.Width!.Value, placement.Height!.Value, placement.Rotation));
    }

    [Fact]
    public void Desk_ResetToDot_ClearsSizeAndRotation()
    {
        var placement = FloorPlanDesk.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), 0.5, 0.5);
        placement.SetShape(0.04, 0.02, 90);

        placement.SetShape(null, null, 45);

        Assert.False(placement.HasShape);
        Assert.Equal(0, placement.Rotation);
    }

    [Theory]
    [InlineData(0.04, null)]
    [InlineData(null, 0.02)]
    [InlineData(0.001, 0.02)]   // below the minimum
    [InlineData(0.04, 0.51)]    // above the maximum
    [InlineData(-0.04, 0.02)]
    [InlineData(double.NaN, 0.02)]
    public void Desk_InvalidShape_Throws(double? width, double? height)
    {
        var placement = FloorPlanDesk.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), 0.5, 0.5);

        Assert.Throws<DomainValidationException>(() => placement.SetShape(width, height, 0));
        Assert.False(placement.HasShape);
    }

    [Theory]
    [InlineData(FloorPlanDesk.MinSize)]
    [InlineData(FloorPlanDesk.MaxSize)]
    public void Desk_ShapeAtTheBounds_IsAccepted(double side)
    {
        var placement = FloorPlanDesk.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), 0.5, 0.5);

        placement.SetShape(side, side, 0);

        Assert.Equal(side, placement.Width);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(90, 90)]
    [InlineData(359.9, 359.9)]
    [InlineData(360, 0)]
    [InlineData(450, 90)]
    [InlineData(-90, 270)]
    [InlineData(-0.01, 0)]
    [InlineData(359.96, 0)]
    [InlineData(-720.5, 359.5)]
    [InlineData(12.34, 12.3)]
    public void Rotation_IsNormalisedTo0To360(double degrees, double expected)
    {
        Assert.Equal(expected, PlanRotation.Normalize(degrees));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Rotation_NotANumber_Throws(double degrees)
    {
        Assert.Throws<DomainValidationException>(() => PlanRotation.Normalize(degrees));
    }

    [Fact]
    public void Image_RejectsEmptyData()
    {
        Assert.Throws<DomainValidationException>(() => FloorPlanImage.Create(Guid.CreateVersion7(), []));
    }
}
