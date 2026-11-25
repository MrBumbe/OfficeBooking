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

    [Fact]
    public void Application_DoesNotReferenceDatabaseProviders()
    {
        // ADR-019: provider-specific code lives only in Infrastructure/Persistence/<Provider>/.
        var references = typeof(AssemblyMarker).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty);

        Assert.DoesNotContain(references, n =>
            n.StartsWith("Npgsql", StringComparison.Ordinal) ||
            n.Contains("SqlServer", StringComparison.Ordinal) ||
            n == "Microsoft.EntityFrameworkCore.Relational");
    }
}
