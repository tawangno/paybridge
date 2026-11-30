using System.Reflection;

namespace Gateway.Integration.Tests;

public class AssemblyReferenceTests
{
    private static readonly string[] SolutionAssemblyPrefixes = ["Platform.", "MockProviders."];

    [Fact]
    public void Gateway_integration_does_not_reference_other_solution_assemblies()
    {
        var referenced = typeof(GatewayIntegrationAssembly).Assembly
            .GetReferencedAssemblies()
            .Select(static name => name.Name ?? string.Empty);

        Assert.DoesNotContain(
            referenced,
            name => SolutionAssemblyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)));
    }

    [Fact]
    public void Marker_type_lives_in_gateway_integration_assembly()
    {
        Assembly assembly = typeof(GatewayIntegrationAssembly).Assembly;

        Assert.Equal("Gateway.Integration", assembly.GetName().Name);
    }
}
