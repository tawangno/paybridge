using FluentAssertions;
using Gateway.Integration.Abstractions;

namespace Gateway.Integration.Tests.Abstractions;

public class AbstractionsTests
{
    [Fact]
    public void Credentials_never_print_the_secret()
    {
        var credentials = new ProviderCredentials("M001", "super-secret-value");

        credentials.ToString().Should().Contain("M001").And.NotContain("super-secret-value");
    }

    [Fact]
    public void Success_result_carries_data_and_status_code()
    {
        var result = GatewayResult<string>.Success("data", 200);

        result.IsSuccess.Should().BeTrue();
        result.Status.Should().Be(GatewayStatus.Success);
        result.Data.Should().Be("data");
        result.RawStatusCode.Should().Be(200);
        result.ErrorCode.Should().BeNull();
    }

    [Fact]
    public void Incomplete_result_keeps_data_and_flags_missing_transaction_id()
    {
        var result = GatewayResult<string>.Incomplete("data", 200);

        result.IsSuccess.Should().BeFalse();
        result.Status.Should().Be(GatewayStatus.AcceptedButIncomplete);
        result.Data.Should().Be("data");
        result.ErrorCode.Should().Be(GatewayErrorCodes.MissingTransactionId);
    }

    [Theory]
    [InlineData(GatewayStatus.Rejected)]
    [InlineData(GatewayStatus.MalformedResponse)]
    [InlineData(GatewayStatus.Timeout)]
    [InlineData(GatewayStatus.TransportError)]
    public void Failure_result_has_no_data(GatewayStatus status)
    {
        var result = GatewayResult<string>.Failure(status, "CODE", "message", 400);

        result.Status.Should().Be(status);
        result.Data.Should().BeNull();
        result.ErrorCode.Should().Be("CODE");
        result.ErrorMessage.Should().Be("message");
        result.RawStatusCode.Should().Be(400);
    }

    [Theory]
    [InlineData(GatewayStatus.Success)]
    [InlineData(GatewayStatus.AcceptedButIncomplete)]
    public void Failure_factory_refuses_non_failure_statuses(GatewayStatus status)
    {
        var act = () => GatewayResult<string>.Failure(status, "CODE", "message");

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Callback_header_lookup_is_case_insensitive()
    {
        var callback = new ProviderCallback("application/json", new Dictionary<string, string> { ["x-signature"] = "abc" }, []);

        callback.GetHeader("X-Signature").Should().Be("abc");
        callback.GetHeader("Missing").Should().BeNull();
    }

    [Fact]
    public void Callback_verification_factories()
    {
        var transaction = new ProviderTransaction("M001", "R1", "T1", 1m, "THB", TransactionKind.Payment, ProviderTransactionStatus.Succeeded, "SUCCESS");

        CallbackVerification.Valid(transaction).Should().Be(new CallbackVerification(true, transaction, null));
        CallbackVerification.Invalid("WHY").Should().Be(new CallbackVerification(false, null, "WHY"));
    }

    [Fact]
    public void Null_logger_accepts_everything()
    {
        var logger = NullGatewayLoggerFactory.Instance.CreateLogger("test");
        var props = new Dictionary<string, object?> { ["k"] = 1 };

        var act = () =>
        {
            logger.Info("i", props);
            logger.Warn("w", props);
            logger.Error("e", new InvalidOperationException(), props);
        };

        act.Should().NotThrow();
        logger.Should().BeSameAs(NullGatewayLogger.Instance);
    }
}
