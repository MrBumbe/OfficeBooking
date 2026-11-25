using OfficeBooking.Application.Common.TimeZones;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Tests.TimeZones;

public class TimeZoneCatalogTests
{
    private static readonly DateTimeOffset Winter = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Summer = new(2026, 7, 15, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Europe/Stockholm")]
    [InlineData("Europe/Berlin")]
    [InlineData("America/New_York")]
    [InlineData("Asia/Tokyo")]
    public void List_OffersCommonIanaCityZones(string id)
    {
        var options = new TimeZoneCatalog().List(Winter);

        Assert.Contains(options, o => o.Id == id);
    }

    [Fact]
    public void List_OnlyContainsIdsTheSiteEntityAccepts_SortedAndDistinct()
    {
        var ids = new TimeZoneCatalog().List(Winter).Select(o => o.Id).ToList();

        Assert.True(ids.Count > 100, $"expected a full zone list, got {ids.Count}");
        Assert.Equal(ids.Order(StringComparer.Ordinal), ids);
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.All(ids, id => Site.Create("Site Alpha", "ALPHA", id));
    }

    [Fact]
    public void Options_ShowCurrentOffsetIncludingDaylightSaving()
    {
        var catalog = new TimeZoneCatalog();

        var winter = catalog.List(Winter).Single(o => o.Id == "Europe/Stockholm");
        var summer = catalog.List(Summer).Single(o => o.Id == "Europe/Stockholm");
        var newYork = catalog.List(Winter).Single(o => o.Id == "America/New_York");

        Assert.Equal("(UTC+01:00) Europe/Stockholm", winter.Label);
        Assert.Equal("(UTC+02:00) Europe/Stockholm", summer.Label);
        Assert.Equal("(UTC-05:00) America/New York", newYork.Label);
        Assert.Equal("Europe", winter.Group);
    }
}
