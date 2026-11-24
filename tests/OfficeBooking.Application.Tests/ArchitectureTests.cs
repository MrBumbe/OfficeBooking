namespace OfficeBooking.Application.Tests;

public class ArchitectureTests
{
    [Theory]
    [InlineData("OfficeBooking.Infrastructure")]
    [InlineData("OfficeBooking.Web")]
    public void Application_DoesNotReferenceOuterLayers(string forbidden)
    {
        var references = typeof(AssemblyMarker).Assembly.GetReferencedAssemblies().Select(a => a.Name);

        Assert.DoesNotContain(forbidden, references);
    }
}
