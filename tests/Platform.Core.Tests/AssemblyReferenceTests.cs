namespace Platform.Core.Tests;

public class AssemblyReferenceTests
{
    private static readonly string[] SolutionAssemblyPrefixes = ["Platform.", "Gateway.", "MockProviders."];

    [Fact]
    public void Platform_core_does_not_reference_other_solution_assemblies()
    {
        var referenced = typeof(PlatformCoreAssembly).Assembly
            .GetReferencedAssemblies()
            .Select(static name => name.Name ?? string.Empty);

        Assert.DoesNotContain(
            referenced,
            name => SolutionAssemblyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)));
    }
}
