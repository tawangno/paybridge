using System.Diagnostics;
using System.Net;
using System.Text.Json;
using FluentAssertions;

namespace Platform.Api.IntegrationTests.MockProviders;

public sealed class SimulateModeTests(MockProvidersFactory factory) : IClassFixture<MockProvidersFactory>
{
    public static TheoryData<string> Providers => new() { "mockpay-a", "mockpay-b" };

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Success_is_the_default_and_sends_one_callback(string provider)
    {
        var reference = NewReference(provider);

        using var response = await CreateAsync(provider, reference, simulate: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        Fields(await response.Content.ReadAsStringAsync()).Should().ContainKey("transactionId");
        await AssertCallbackCountAsync(reference, 1);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Explicit_success_behaves_like_default(string provider)
    {
        var reference = NewReference(provider);

        using var response = await CreateAsync(provider, reference, "success");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertCallbackCountAsync(reference, 1);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Timeout_holds_the_response_and_settles_without_a_callback(string provider)
    {
        var reference = NewReference(provider);
        var stopwatch = Stopwatch.StartNew();

        using var response = await CreateAsync(provider, reference, "timeout");

        stopwatch.Elapsed.Should().BeGreaterThanOrEqualTo(MockProvidersFactory.SimulatedTimeout - TimeSpan.FromMilliseconds(20));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var query = await QueryAsync(provider, reference);
        Fields(await query.Content.ReadAsStringAsync())["status"].Should().Be("SUCCESS");
        await AssertCallbackCountAsync(reference, 0);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Timeout_is_observed_by_a_client_with_a_shorter_timeout(string provider)
    {
        var reference = NewReference(provider);
        using var client = factory.CreateClient();
        client.Timeout = TimeSpan.FromMilliseconds(100);

        var act = async () => await client.SendAsync(BuildCreate(provider, reference, "timeout"));

        await act.Should().ThrowAsync<TaskCanceledException>();
        await WaitForStatusAsync(provider, reference, "SUCCESS");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Malformed_returns_200_with_unparseable_json(string provider)
    {
        var reference = NewReference(provider);

        using var response = await CreateAsync(provider, reference, "malformed");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        var body = await response.Content.ReadAsStringAsync();
        var parse = () => JsonDocument.Parse(body);
        parse.Should().Throw<JsonException>();
        await AssertCallbackCountAsync(reference, 1);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Accepted_incomplete_returns_200_without_transaction_id_but_is_recorded(string provider)
    {
        var reference = NewReference(provider);

        using var response = await CreateAsync(provider, reference, "accepted_incomplete");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var fields = Fields(await response.Content.ReadAsStringAsync());
        fields.Should().NotContainKey("transactionId");
        fields["code"].Should().Be("0000");

        await AssertCallbackCountAsync(reference, 1);
        using var query = await QueryAsync(provider, reference);
        Fields(await query.Content.ReadAsStringAsync()).Should().ContainKey("transactionId");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Duplicate_callback_delivers_the_same_callback_twice(string provider)
    {
        var reference = NewReference(provider);

        using var response = await CreateAsync(provider, reference, "duplicate_callback");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var calls = await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal), count: 2);
        calls.Should().HaveCount(2);
        calls[0].BodyText.Should().Be(calls[1].BodyText);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Unknown_simulate_value_is_rejected(string provider)
    {
        using var response = await CreateAsync(provider, NewReference(provider), "explode");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Duplicate_reference_returns_409_even_with_a_different_simulate_mode(string provider)
    {
        var reference = NewReference(provider);

        using var first = await CreateAsync(provider, reference, "accepted_incomplete");
        using var second = await CreateAsync(provider, reference, "success");

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    private async Task<HttpResponseMessage> CreateAsync(string provider, string reference, string? simulate)
    {
        using var client = factory.CreateClient();
        return await client.SendAsync(BuildCreate(provider, reference, simulate));
    }

    private static HttpRequestMessage BuildCreate(string provider, string reference, string? simulate) =>
        provider == "mockpay-a"
            ? new HttpRequestMessage(HttpMethod.Post, new Uri("/mockpay-a/payments", UriKind.Relative))
            {
                Content = MockPayATests.SignedJson(reference, "15000", simulate),
            }
            : MockPayBTests.SignedRequest("/mockpay-b/payments", reference, "150.00", simulate);

    private async Task<HttpResponseMessage> QueryAsync(string provider, string reference)
    {
        using var client = factory.CreateClient();
        return provider == "mockpay-a"
            ? await client.GetAsync(MockPayATests.QueryUri(reference))
            : await client.SendAsync(MockPayBTests.QueryRequest(reference));
    }

    private async Task WaitForStatusAsync(string provider, string reference, string status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        string? current = null;
        while (DateTime.UtcNow < deadline)
        {
            using var response = await QueryAsync(provider, reference);
            if (response.IsSuccessStatusCode)
            {
                current = Fields(await response.Content.ReadAsStringAsync())["status"];
                if (current == status)
                {
                    return;
                }
            }

            await Task.Delay(50);
        }

        current.Should().Be(status);
    }

    private async Task AssertCallbackCountAsync(string reference, int expected)
    {
        // Wait for the expected callbacks, then a little longer to catch unexpected extras.
        await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal), Math.Max(expected, 1), TimeSpan.FromSeconds(expected == 0 ? 0.5 : 5));
        await Task.Delay(MockProvidersFactory.CallbackDelay * 4);
        factory.Callbacks.Calls.Count(c => c.BodyText.Contains(reference, StringComparison.Ordinal)).Should().Be(expected);
    }

    private static string NewReference(string provider) =>
        (provider == "mockpay-a" ? MockPayATests.NewReference() : MockPayBTests.NewReference()) + "-SIM";

    private static Dictionary<string, string> Fields(string json) => MockPayBTests.ReadFields(json);
}
