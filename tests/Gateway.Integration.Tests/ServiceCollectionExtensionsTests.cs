using FluentAssertions;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Common;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Gateway.Integration.Tests;

public class ServiceCollectionExtensionsTests
{
    private static ServiceProvider Build(Action<GatewayIntegrationOptions>? configure = null, Action<IServiceCollection>? extra = null)
    {
        var services = new ServiceCollection();
        extra?.Invoke(services);
        services.AddGatewayIntegration(o =>
        {
            o.MockPayA.BaseAddress = new Uri("https://mock.test/mockpay-a");
            o.MockPayB.BaseAddress = new Uri("https://mock.test/mockpay-b/");
            configure?.Invoke(o);
        });
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Registers_both_providers_in_the_registry()
    {
        using var provider = Build();

        var registry = provider.GetRequiredService<IPaymentProviderRegistry>();

        registry.Names.Should().BeEquivalentTo("mockpay-a", "mockpay-b");
        registry.TryGet("MOCKPAY-A", out var a).Should().BeTrue();
        a.Should().BeOfType<MockPayAProvider>();
        registry.TryGet("unknown", out _).Should().BeFalse();
        registry.TryGet(null!, out _).Should().BeFalse();
    }

    [Fact]
    public void Typed_clients_get_base_address_with_trailing_slash_and_no_httpclient_timeout()
    {
        using var provider = Build();
        var factory = provider.GetRequiredService<IHttpClientFactory>();

        var client = factory.CreateClient(typeof(MockPayAApiClient).Name);

        client.BaseAddress.Should().Be(new Uri("https://mock.test/mockpay-a/"));
        client.Timeout.Should().Be(Timeout.InfiniteTimeSpan);
    }

    [Fact]
    public void Missing_base_address_fails_options_validation()
    {
        using var provider = Build(o => o.MockPayB.BaseAddress = null);

        var act = () => provider.GetRequiredService<IOptions<GatewayIntegrationOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*MockPayB*");
    }

    [Fact]
    public void Uses_ilogger_when_available_and_an_explicit_factory_when_registered()
    {
        using var withLogging = Build(extra: s => s.AddLogging());
        using var withCustom = Build(extra: s => s.AddSingleton<IGatewayLoggerFactory>(new RecordingGatewayLoggerFactory()));

        withLogging.GetRequiredService<IGatewayLoggerFactory>().Should().BeOfType<MicrosoftGatewayLoggerFactory>();
        withCustom.GetRequiredService<IGatewayLoggerFactory>().Should().BeOfType<RecordingGatewayLoggerFactory>();
    }

    [Fact]
    public void Registry_refuses_duplicate_names()
    {
        var logs = new RecordingGatewayLoggerFactory();
        var a = new MockPayAProvider(new MockPayAApiClient(new HttpClient(), TestData.Options(), logs), new MockPayACallbackVerifier(logs));

        var act = () => new PaymentProviderRegistry([a, a]);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Microsoft_logger_adapter_forwards_structured_properties()
    {
        var sink = new ListLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(sink).SetMinimumLevel(LogLevel.Trace));
        var logger = new MicrosoftGatewayLoggerFactory(loggerFactory).CreateLogger("cat");

        logger.Info("hello", new Dictionary<string, object?> { ["Provider"] = "mockpay-a" });
        logger.Warn("warn");
        logger.Error("boom", new InvalidOperationException("x"));

        sink.Entries.Select(e => e.Level).Should().Equal(LogLevel.Information, LogLevel.Warning, LogLevel.Error);
        sink.Entries[0].Message.Should().Be("hello (Provider=mockpay-a)");
        sink.Entries[0].Properties.Should().Contain(new KeyValuePair<string, object?>("Provider", "mockpay-a"));
        sink.Entries[1].Message.Should().Be("warn");
        sink.Entries[2].Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public void Microsoft_logger_adapter_skips_disabled_levels()
    {
        var sink = new ListLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(sink).SetMinimumLevel(LogLevel.Error));

        new MicrosoftGatewayLoggerFactory(loggerFactory).CreateLogger("cat").Info("hidden");

        sink.Entries.Should().BeEmpty();
    }

    private sealed record Entry(LogLevel Level, string Message, Exception? Exception, IReadOnlyList<KeyValuePair<string, object?>> Properties);

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        public List<Entry> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new ListLogger(Entries);

        public void Dispose()
        {
        }

        private sealed class ListLogger(List<Entry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var properties = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
                entries.Add(new Entry(logLevel, formatter(state, exception), exception, properties.ToList()));
            }
        }
    }
}
