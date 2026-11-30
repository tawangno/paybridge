namespace Platform.Api.IntegrationTests;

public class ApiAssemblyTests
{
    [Fact]
    public void Api_entry_point_is_visible_to_tests()
    {
        var assemblyName = typeof(Program).Assembly.GetName().Name;

        Assert.Equal("Platform.Api", assemblyName);
    }
}
