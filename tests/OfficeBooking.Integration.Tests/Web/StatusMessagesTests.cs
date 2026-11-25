using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Integration.Tests.Web;

public class StatusMessagesTests
{
    private const string StatusMessagesKey = "ob.status";

    [Fact]
    public void AddStatusMessage_MultipleMessages_AreReturnedInOrderAndOnlyOnce()
    {
        var tempData = NewTempData();

        tempData.AddStatusMessage(StatusLevel.Success, "First");
        tempData.AddStatusMessage(StatusLevel.Warning, "Second");

        Assert.Equal(
            [new StatusMessage(StatusLevel.Success, "First"), new StatusMessage(StatusLevel.Warning, "Second")],
            tempData.TakeStatusMessages());
        Assert.Empty(tempData.TakeStatusMessages());
    }

    [Fact]
    public void TakeStatusMessages_WithCorruptValue_ReturnsEmpty()
    {
        var tempData = NewTempData();
        tempData[StatusMessagesKey] = "{not json";

        Assert.Empty(tempData.TakeStatusMessages());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AddStatusMessage_WithBlankText_Throws(string text)
    {
        var tempData = NewTempData();

        Assert.ThrowsAny<ArgumentException>(() => tempData.AddStatusMessage(StatusLevel.Info, text));
    }

    private static TempDataDictionary NewTempData() => new(new DefaultHttpContext(), new InMemoryTempDataProvider());

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private IDictionary<string, object> _values = new Dictionary<string, object>();

        public IDictionary<string, object> LoadTempData(HttpContext context) => _values;

        public void SaveTempData(HttpContext context, IDictionary<string, object> values) => _values = values;
    }
}
