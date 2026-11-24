namespace OfficeBooking.Integration.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Infrastructure_DoesNotReferenceWeb()
    {
        var references = typeof(Infrastructure.AssemblyMarker).Assembly.GetReferencedAssemblies().Select(a => a.Name);

        Assert.DoesNotContain("OfficeBooking.Web", references);
    }
}
