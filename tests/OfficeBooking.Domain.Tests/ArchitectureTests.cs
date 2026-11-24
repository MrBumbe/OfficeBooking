namespace OfficeBooking.Domain.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Domain_DoesNotReferenceOtherOfficeBookingAssemblies()
    {
        var references = typeof(AssemblyMarker).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name)
            .Where(n => n is not null && n.StartsWith("OfficeBooking", StringComparison.Ordinal));

        Assert.Empty(references);
    }
}
