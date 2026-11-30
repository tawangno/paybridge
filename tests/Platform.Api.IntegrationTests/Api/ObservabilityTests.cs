using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Platform.Core.Observability;

namespace Platform.Api.IntegrationTests.Api;

/// <summary>Correlation ids, health endpoints and metrics of the API (Phase 8).</summary>
[Collection(ApiCollection.Name)]
public sealed class ObservabilityTests(ApiTestEnvironment env)
{
    [Fact]
    public async Task Correlation_id_is_echoed_and_travels_to_the_provider_and_back_on_the_callback()
    {
        using var tenant = await env.CreateTenantAsync();
        var correlationId = "test-" + Guid.NewGuid().ToString("N");
        var reference = "COR-" + Guid.NewGuid().ToString("N")[..10];
        tenant.Http.DefaultRequestHeaders.Add(CorrelationContext.HeaderName, correlationId);

        using var created = await tenant.CreateAsync("/v1/payments", new { reference, amount = 10m, currency = "THB", provider = "mockpay-b" });

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        created.Headers.GetValues(CorrelationContext.HeaderName).Should().Equal(correlationId);

        // The mock provider echoes the id it received on its callback, so this proves API -> provider -> API.
        var callbacks = await env.Mock.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal));
        callbacks[0].Headers.Should().ContainKey(CorrelationContext.HeaderName)
            .WhoseValue.Should().Be(correlationId);
    }

    [Theory]
    [InlineData("has spaces in it")]
    [InlineData("<script>")]
    public async Task An_unsafe_incoming_correlation_id_is_replaced(string unsafeId)
    {
        using var client = env.Api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/health/live", UriKind.Relative));
        request.Headers.TryAddWithoutValidation(CorrelationContext.HeaderName, unsafeId);

        using var response = await client.SendAsync(request);

        var echoed = response.Headers.GetValues(CorrelationContext.HeaderName).Single();
        echoed.Should().NotBe(unsafeId);
        CorrelationContext.IsValid(echoed).Should().BeTrue();
    }

    [Fact]
    public async Task Health_endpoints_report_live_and_ready()
    {
        using var client = env.Api.CreateClient();

        using var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative));
        using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));

        live.StatusCode.Should().Be(HttpStatusCode.OK);
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("status").GetString().Should().Be("Healthy");
        body.RootElement.GetProperty("checks").GetProperty("postgres").GetProperty("status").GetString().Should().Be("Healthy");
        body.RootElement.GetProperty("checks").GetProperty("redis").GetProperty("status").GetString().Should().Be("Healthy");
    }

    [Fact]
    public async Task Ready_is_degraded_but_200_when_redis_is_unreachable()
    {
        var api = env.Track(new ApiFactory(env.ConnectionString, env.Mock, "localhost:1,connectTimeout=500"));
        using var client = api.CreateClient();

        using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));

        ready.StatusCode.Should().Be(HttpStatusCode.OK, "requests are served from the database while Redis is down");
        using var body = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("status").GetString().Should().Be("Degraded");
        body.RootElement.GetProperty("checks").GetProperty("redis").GetProperty("status").GetString().Should().Be("Degraded");
    }

    [Fact]
    public async Task Ready_is_503_when_postgres_is_unreachable_while_live_stays_200()
    {
        var api = env.Track(new ApiFactory(
            "Host=localhost;Port=1;Database=none;Username=none;Password=none;Timeout=2",
            env.Mock,
            env.RedisConnectionString,
            settings: new Dictionary<string, string> { ["Database:MigrateOnStartup"] = "false" }));
        using var client = api.CreateClient();

        using var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative));
        using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));

        live.StatusCode.Should().Be(HttpStatusCode.OK);
        ready.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ready.Content.ReadAsStringAsync()).Should().NotContain("Port=1", "connection details are never exposed");
    }

    [Fact]
    public async Task Status_changes_and_provider_latency_are_recorded_as_metrics()
    {
        var statuses = new ConcurrentBag<(string Provider, string Status)>();
        var latencies = new ConcurrentBag<(string Provider, string Outcome)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == PlatformTelemetry.MeterName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            if (instrument.Name == "paybridge.transactions.status_changes")
            {
                statuses.Add((Tag(tags, "provider"), Tag(tags, "status")));
            }
        });
        listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) =>
        {
            if (instrument.Name == "paybridge.provider.request.duration")
            {
                latencies.Add((Tag(tags, "provider"), Tag(tags, "outcome")));
            }
        });
        listener.Start();

        using var tenant = await env.CreateTenantAsync();
        var reference = "MET-" + Guid.NewGuid().ToString("N")[..10];
        using (var created = await tenant.CreateAsync("/v1/payments", new { reference, amount = 10m, currency = "THB", provider = "mockpay-a" }))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        await env.Mock.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!statuses.Contains(("mockpay-a", "Succeeded")) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        statuses.Should().Contain(("mockpay-a", "Pending")).And.Contain(("mockpay-a", "Succeeded"));
        latencies.Should().Contain(("mockpay-a", "200"));
    }

    private static string Tag(ReadOnlySpan<KeyValuePair<string, object?>> tags, string name)
    {
        foreach (var tag in tags)
        {
            if (tag.Key == name)
            {
                return tag.Value?.ToString() ?? string.Empty;
            }
        }

        return string.Empty;
    }
}
