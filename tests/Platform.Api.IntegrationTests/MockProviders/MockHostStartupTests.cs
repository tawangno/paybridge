using System.Net;
using FluentAssertions;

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
        using var factory = new MockProvidersFactory();
        factory.Overrides[key] = string.Empty;

        var start = () => factory.CreateClient();

        start.Should().Throw<Exception>()
            .Which.ToString().Should().Contain(key);
    }
}
