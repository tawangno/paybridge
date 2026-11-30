extern alias MockHost;

using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using MockHost::MockProviders.Host.Common;

namespace Platform.Api.IntegrationTests.MockProviders;

public class CallbackDispatcherTests
{
    private const string TestProvider = "test-provider";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Settles_transaction_then_delivers_callback_the_requested_number_of_times(int deliveries)
    {
        using var factory = CreateFactory();
        var (queue, transaction) = Arrange(factory, "REF-DELIVER-" + deliveries);

        queue.Enqueue(new CallbackJob(transaction, deliveries));
        var calls = await factory.Callbacks.WaitForAsync(c => c.BodyText == transaction.Reference, deliveries);

        calls.Should().HaveCount(deliveries);
        calls.Should().OnlyContain(c => c.RequestUri == transaction.CallbackUrl);
        transaction.Status.Should().Be(TransactionStatus.Success);
    }

    [Fact]
    public async Task Zero_deliveries_settles_without_sending_a_callback()
    {
        using var factory = CreateFactory();
        var (queue, transaction) = Arrange(factory, "REF-SILENT");

        queue.Enqueue(new CallbackJob(transaction, 0));
        await WaitUntilAsync(() => transaction.Status == TransactionStatus.Success);
        await Task.Delay(MockProvidersFactory.CallbackDelay * 3);

        factory.Callbacks.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Transaction_stays_pending_until_the_callback_delay_passes()
    {
        using var factory = CreateFactory();
        factory.Overrides["MockProviders:CallbackDelay"] = "00:00:05";
        var (queue, transaction) = Arrange(factory, "REF-DELAYED");

        queue.Enqueue(new CallbackJob(transaction, 1));
        await Task.Delay(200);

        transaction.Status.Should().Be(TransactionStatus.Pending);
        factory.Callbacks.Calls.Should().BeEmpty();
    }

    private static MockProvidersFactory CreateFactory()
    {
        var factory = new MockProvidersFactory();
        factory.ConfigureTestServices = services =>
            services.AddSingleton<ICallbackRequestFactory, EchoReferenceCallbackFactory>();
        return factory;
    }

    private static (CallbackQueue Queue, MockTransaction Transaction) Arrange(MockProvidersFactory factory, string reference)
    {
        _ = factory.Server; // start the host
        var transaction = new MockTransaction
        {
            Provider = TestProvider,
            Kind = TransactionKind.Payment,
            MerchantId = "M-TEST",
            Reference = reference,
            TransactionId = "TXN-" + reference,
            Amount = 150.00m,
            Currency = "THB",
            CallbackUrl = new Uri("https://merchant.example/callbacks/" + reference),
            CreatedAt = DateTimeOffset.UtcNow,
        };
        return (factory.Services.GetRequiredService<CallbackQueue>(), transaction);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
    }

    private sealed class EchoReferenceCallbackFactory : ICallbackRequestFactory
    {
        public string Provider => TestProvider;

        public HttpRequestMessage Create(MockTransaction transaction) =>
            new(HttpMethod.Post, transaction.CallbackUrl) { Content = new StringContent(transaction.Reference) };
    }
}
