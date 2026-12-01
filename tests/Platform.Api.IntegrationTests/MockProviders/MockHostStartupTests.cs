extern alias MockHost;

using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MockHost::MockProviders.Host;

namespace Platform.Api.IntegrationTests.MockProviders;

public class MockHostStartupTests
{
    [Fact]
    public async Task Swagger_document_is_served_in_development()
    {
        using var factory = new MockProvidersFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/swagger/v1/swagger.json", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("MockProviders:MockPayA:Secret")]
    [InlineData("MockProviders:MockPayB:Secret")]
    public void Host_refuses_to_start_without_a_secret(string key)
    {
        // The same validators ValidateOnStart runs, checked directly: they must name the missing setting.
        var settings = new Dictionary<string, string?>
        {
            ["MockProviders:MockPayA:Secret"] = TestSecrets.MockPayA,
            ["MockProviders:MockPayB:Secret"] = TestSecrets.MockPayB,
            [key] = string.Empty,
        };
        using var services = new ServiceCollection()
            .AddMockProviders(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
            .BuildServiceProvider();

        var validate = () => services.GetRequiredService<IOptions<MockProviderOptions>>().Value;

        validate.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain(key);

        // And the real host does not start. WebApplicationFactory sometimes surfaces a failed start as an
        // ObjectDisposedException instead of the original error (a race in its deferred host), so only the
        // failure itself is asserted here.
        using var factory = new MockProvidersFactory();
        factory.Overrides[key] = string.Empty;
        var start = () => factory.CreateClient();
        start.Should().Throw<Exception>();
    }
}
