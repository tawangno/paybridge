using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace Platform.Api.IntegrationTests.Api;

/// <summary>Rate limiting per API key and the Development-only Swagger test endpoint (Phase 8).</summary>
[Collection(ApiCollection.Name)]
public sealed class SecurityTests(ApiTestEnvironment env)
{
    [Fact]
    public async Task Each_api_key_has_its_own_rate_limit_and_429_says_when_to_retry()
    {
        var api = env.Track(new ApiFactory(env.ConnectionString, env.Mock, env.RedisConnectionString,
            settings: new Dictionary<string, string> { ["RateLimiting:PermitLimit"] = "3", ["RateLimiting:Window"] = "00:01:00" }));
        using var busy = await env.CreateTenantAsync();
        using var quiet = await env.CreateTenantAsync();
        using var busyClient = Client(api, busy.ApiKey);
        using var quietClient = Client(api, quiet.ApiKey);

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            using var response = await busyClient.GetAsync(new Uri("/v1/payments/NOPE", UriKind.Relative));
            codes.Add(response.StatusCode);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                response.Headers.RetryAfter.Should().NotBeNull();
                response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            }
        }

        using var other = await quietClient.GetAsync(new Uri("/v1/payments/NOPE", UriKind.Relative));

        codes.Should().Equal(HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.TooManyRequests);
        other.StatusCode.Should().Be(HttpStatusCode.NotFound, "another tenant's budget is untouched");
    }

    [Fact]
    public async Task Health_endpoints_are_not_rate_limited()
    {
        var api = env.Track(new ApiFactory(env.ConnectionString, env.Mock, env.RedisConnectionString,
            settings: new Dictionary<string, string> { ["RateLimiting:PermitLimit"] = "1" }));
        using var client = api.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            using var health = await client.GetAsync(new Uri("/health/live", UriKind.Relative));
            health.StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task The_swagger_test_endpoint_does_not_exist_outside_development()
    {
        using var tenant = await env.CreateTenantAsync();
        using var client = env.Api.CreateClient();

        using var response = await client.PostAsJsonAsync(new Uri("/dev/test-payment", UriKind.Relative), new
        {
            apiKey = tenant.ApiKey,
            payment = new { reference = "DEV-" + Guid.NewGuid().ToString("N")[..8], amount = 1m, currency = "THB", provider = "mockpay-a" },
        });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task In_development_the_test_endpoint_creates_a_payment_and_is_documented_as_a_warning()
    {
        var api = env.Track(new ApiFactory(env.ConnectionString, env.Mock, env.RedisConnectionString, environment: "Development"));
        using var tenant = await env.CreateTenantAsync();
        using var client = api.CreateClient();
        var reference = "DEV-" + Guid.NewGuid().ToString("N")[..8];

        using var unauthorized = await client.PostAsJsonAsync(new Uri("/dev/test-payment", UriKind.Relative), new
        {
            apiKey = "pbk_not-a-key",
            payment = new { reference, amount = 1m, currency = "THB", provider = "mockpay-a" },
        });
        using var created = await client.PostAsJsonAsync(new Uri("/dev/test-payment", UriKind.Relative), new
        {
            apiKey = tenant.ApiKey,
            payment = new { reference, amount = 1m, currency = "THB", provider = "mockpay-a" },
        });
        using var fetched = await tenant.Http.GetAsync(new Uri("/v1/payments/" + reference, UriKind.Relative));
        using var swagger = JsonDocument.Parse(await client.GetStringAsync(new Uri("/swagger/v1/swagger.json", UriKind.Relative)));

        unauthorized.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        fetched.StatusCode.Should().Be(HttpStatusCode.OK, "the payment belongs to the tenant whose key was in the body");
        swagger.RootElement.GetProperty("paths").GetProperty("/dev/test-payment").GetProperty("post").GetProperty("summary").GetString()
            .Should().StartWith("WARNING");
    }

    private static HttpClient Client(ApiFactory api, string apiKey)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        return client;
    }
}
