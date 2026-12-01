extern alias WorkerHost;

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Api.IntegrationTests.Api;
using Platform.Api.Payments;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Api.IntegrationTests.Worker;

[Collection(ApiCollection.Name)]
public sealed class WorkerJobTests(ApiTestEnvironment env)
{
    private static string NewReference(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..12];

    private static object Body(string reference, string provider = "mockpay-a", string? simulate = null) => new
    {
        reference,
        amount = 150.00m,
        currency = "THB",
        provider,
        providerOptions = simulate is null ? null : new Dictionary<string, string> { ["simulate"] = simulate },
    };

    private Task<Payment> PaymentAsync(Guid tenantId, string reference) =>
        env.WithDbAsync(db => db.Payments.SingleAsync(p => p.TenantId == tenantId && p.Reference == reference));

    private Task<int> LedgerCountAsync(Guid paymentId) =>
        env.WithDbAsync(db => db.LedgerEntries.CountAsync(l => l.PaymentId == paymentId));

    /// <summary>Creates a payment whose callback is lost; the provider has it as SUCCESS, we have it Pending.</summary>
    private async Task<string> CreateWithLostCallbackAsync(TenantClient tenant, string provider = "mockpay-a")
    {
        var reference = NewReference("LOST");
        env.DroppedReferences[reference] = true;
        using var response = await tenant.CreateAsync("/v1/payments", Body(reference, provider));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        await env.Mock.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal));
        (await PaymentAsync(tenant.TenantId, reference)).Status.Should().Be(PaymentStatus.Pending);
        return reference;
    }

    [Theory]
    [InlineData("mockpay-a")]
    [InlineData("mockpay-b")]
    public async Task Poller_recovers_a_payment_whose_create_call_timed_out(string provider)
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference("TMO");
        using var created = await tenant.CreateAsync("/v1/payments", Body(reference, provider, "timeout"));
        var afterCreate = await created.Content.ReadFromJsonAsync<TransactionResponse>();
        afterCreate!.Status.Should().Be("Pending");
        afterCreate.ProviderTransactionId.Should().BeNull("the API never saw the provider's response");

        await using var worker = new WorkerHarness(env, new ProviderCallCounter(), new WebhookReceiver());
        await worker.Poller.RunOnceAsync(CancellationToken.None);

        var payment = await PaymentAsync(tenant.TenantId, reference);
        payment.Status.Should().Be(PaymentStatus.Succeeded);
        payment.ProviderTxnId.Should().NotBeNullOrEmpty();
        (await LedgerCountAsync(payment.Id)).Should().Be(1);
        (await env.WithDbAsync(db => db.Payments.CountAsync(p => p.Reference == reference))).Should().Be(1, "recovery queries, it never re-creates");
    }

    [Fact]
    public async Task Poller_completes_a_payment_whose_callback_was_lost_and_a_late_callback_adds_nothing()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = await CreateWithLostCallbackAsync(tenant);

        await using var worker = new WorkerHarness(env, new ProviderCallCounter(), new WebhookReceiver());
        await worker.Poller.RunOnceAsync(CancellationToken.None);

        var payment = await PaymentAsync(tenant.TenantId, reference);
        payment.Status.Should().Be(PaymentStatus.Succeeded);
        (await LedgerCountAsync(payment.Id)).Should().Be(1);

        // The lost callback finally arrives.
        var late = env.Mock.Callbacks.Calls.First(c => c.BodyText.Contains(reference, StringComparison.Ordinal));
        using var client = env.Api.CreateClient();
        using var content = new ByteArrayContent(late.Body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(late.ContentType!);
        using var response = await client.PostAsync(new Uri("/callbacks/mockpay-a", UriKind.Relative), content);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await LedgerCountAsync(payment.Id)).Should().Be(1);
    }

    [Theory]
    [InlineData("mockpay-a")]
    [InlineData("mockpay-b")]
    public async Task Poller_completes_a_payout_whose_callback_was_lost(string provider)
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference("LOSTPO");
        env.DroppedReferences[reference] = true;
        using (var response = await tenant.CreateAsync("/v1/payouts", Body(reference, provider)))
        {
            response.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        await env.Mock.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal));
        var before = await env.WithDbAsync(db => db.Payouts.SingleAsync(p => p.TenantId == tenant.TenantId && p.Reference == reference));
        before.Status.Should().Be(PaymentStatus.Pending);

        await using var worker = new WorkerHarness(env, new ProviderCallCounter(), new WebhookReceiver());
        await worker.Poller.RunOnceAsync(CancellationToken.None);
        await worker.Poller.RunOnceAsync(CancellationToken.None);

        var payout = await env.WithDbAsync(db => db.Payouts.SingleAsync(p => p.Id == before.Id));
        payout.Status.Should().Be(PaymentStatus.Succeeded);
        (await env.WithDbAsync(db => db.LedgerEntries.CountAsync(l => l.PayoutId == payout.Id))).Should().Be(1);
    }

    [Fact]
    public async Task Expiry_expires_payouts_unknown_to_the_provider()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference("GHOSTPO");
        await env.WithDbAsync(db =>
        {
            db.Payouts.Add(new Payout
            {
                TenantId = tenant.TenantId,
                Reference = reference,
                Amount = 5m,
                Currency = "THB",
                Provider = "mockpay-b",
                Status = PaymentStatus.Pending,
                CreatedAt = DateTimeOffset.UtcNow.AddHours(-1),
                UpdatedAt = DateTimeOffset.UtcNow.AddHours(-1),
            });
            return db.SaveChangesAsync();
        });

        await using var worker = new WorkerHarness(env, new ProviderCallCounter(), new WebhookReceiver());
        await worker.Expiry.RunOnceAsync(CancellationToken.None);

        var payout = await env.WithDbAsync(db => db.Payouts.SingleAsync(p => p.TenantId == tenant.TenantId && p.Reference == reference));
        payout.Status.Should().Be(PaymentStatus.Expired);
        payout.FailureCode.Should().Be("EXPIRED_NOT_FOUND_AT_PROVIDER");
        (await env.WithDbAsync(db => db.LedgerEntries.CountAsync(l => l.PayoutId == payout.Id))).Should().Be(0);
    }

    [Fact]
    public async Task Two_worker_instances_never_check_the_same_payment_twice()
    {
        using var tenant = await env.CreateTenantAsync();
        var references = new List<string>();
        for (var i = 0; i < 12; i++)
        {
            references.Add(await CreateWithLostCallbackAsync(tenant, i % 2 == 0 ? "mockpay-a" : "mockpay-b"));
        }

        var counter = new ProviderCallCounter();
        await using var first = new WorkerHarness(env, counter, new WebhookReceiver(), new Dictionary<string, string?> { ["Worker:Poller:BatchSize"] = "3" });
        await using var second = new WorkerHarness(env, counter, new WebhookReceiver(), new Dictionary<string, string?> { ["Worker:Poller:BatchSize"] = "3" });

        for (var round = 0; round < 8; round++)
        {
            await Task.WhenAll(first.Poller.RunOnceAsync(CancellationToken.None), second.Poller.RunOnceAsync(CancellationToken.None));
        }

        foreach (var reference in references)
        {
            counter.For("/payments/" + reference).Should().Be(1, $"{reference} must be queried exactly once");
            var payment = await PaymentAsync(tenant.TenantId, reference);
            payment.Status.Should().Be(PaymentStatus.Succeeded);
            (await LedgerCountAsync(payment.Id)).Should().Be(1);
        }
    }

    [Fact]
    public async Task Expiry_expires_payments_unknown_to_the_provider_but_applies_known_ones()
    {
        using var tenant = await env.CreateTenantAsync();
        var unknown = NewReference("GHOST");
        await env.WithDbAsync(db =>
        {
            db.Payments.Add(new Payment
            {
                TenantId = tenant.TenantId,
                Reference = unknown,
                Amount = 5m,
                Currency = "THB",
                Provider = "mockpay-a",
                Status = PaymentStatus.Pending,
                CreatedAt = DateTimeOffset.UtcNow.AddHours(-1),
                UpdatedAt = DateTimeOffset.UtcNow.AddHours(-1),
            });
            return db.SaveChangesAsync();
        });
        var known = await CreateWithLostCallbackAsync(tenant);

        await using var worker = new WorkerHarness(env, new ProviderCallCounter(), new WebhookReceiver());
        await worker.Expiry.RunOnceAsync(CancellationToken.None);

        var ghost = await PaymentAsync(tenant.TenantId, unknown);
        ghost.Status.Should().Be(PaymentStatus.Expired);
        ghost.FailureCode.Should().Be("EXPIRED_NOT_FOUND_AT_PROVIDER");
        (await LedgerCountAsync(ghost.Id)).Should().Be(0);
        (await PaymentAsync(tenant.TenantId, known)).Status.Should().Be(PaymentStatus.Succeeded);
    }

    [Fact]
    public async Task Expiry_respects_the_minimum_age()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = await CreateWithLostCallbackAsync(tenant);

        await using var worker = new WorkerHarness(env, new ProviderCallCounter(), new WebhookReceiver(), new Dictionary<string, string?> { ["Worker:Expiry:PendingAge"] = "00:30:00" });
        await worker.Expiry.RunOnceAsync(CancellationToken.None);

        (await PaymentAsync(tenant.TenantId, reference)).Status.Should().Be(PaymentStatus.Pending);
    }

    [Fact]
    public async Task Reconciliation_reports_differences_without_changing_payments_or_payouts()
    {
        using var tenant = await env.CreateTenantAsync();
        var mismatched = await CreateWithLostCallbackAsync(tenant); // provider SUCCESS, local Pending
        var missing = NewReference("MISS");
        var mismatchedPayout = NewReference("LOSTPO");
        env.DroppedReferences[mismatchedPayout] = true;
        using (var response = await tenant.CreateAsync("/v1/payouts", Body(mismatchedPayout, "mockpay-a")))
        {
            response.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        await env.Mock.Callbacks.WaitForAsync(c => c.BodyText.Contains(mismatchedPayout, StringComparison.Ordinal));
        var missingPayout = NewReference("MISSPO");
        await env.WithDbAsync(db =>
        {
            db.Payments.Add(new Payment
            {
                TenantId = tenant.TenantId, Reference = missing, Amount = 1m, Currency = "THB", Provider = "mockpay-b",
                Status = PaymentStatus.Succeeded, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            db.Payouts.Add(new Payout
            {
                TenantId = tenant.TenantId, Reference = missingPayout, Amount = 2m, Currency = "THB", Provider = "mockpay-b",
                Status = PaymentStatus.Succeeded, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            return db.SaveChangesAsync();
        });

        await using var worker = new WorkerHarness(env, new ProviderCallCounter(), new WebhookReceiver());
        await worker.Reconciliation.RunOnceAsync(CancellationToken.None);

        var runId = worker.Reconciliation.LastRunId;
        runId.Should().NotBeNull();
        var rows = await env.WithDbAsync(db => db.ReconciliationResults.Where(r => r.RunId == runId && r.TenantId == tenant.TenantId).ToListAsync());
        rows.Should().ContainSingle(r => r.Reference == mismatched && r.Kind == "payment" && r.Discrepancy == "STATUS_MISMATCH" && r.LocalStatus == "Pending" && r.ProviderStatus == "SUCCESS");
        rows.Should().ContainSingle(r => r.Reference == missing && r.Kind == "payment" && r.Discrepancy == "MISSING_AT_PROVIDER");
        rows.Should().ContainSingle(r => r.Reference == mismatchedPayout && r.Kind == "payout" && r.Discrepancy == "STATUS_MISMATCH" && r.ProviderStatus == "SUCCESS");
        rows.Should().ContainSingle(r => r.Reference == missingPayout && r.Kind == "payout" && r.Discrepancy == "MISSING_AT_PROVIDER");
        var payoutRow = rows.Single(r => r.Reference == mismatchedPayout);
        (await env.WithDbAsync(db => db.Payouts.AnyAsync(p => p.Id == payoutRow.TransactionId))).Should().BeTrue("TransactionId points at the payout");
        (await PaymentAsync(tenant.TenantId, mismatched)).Status.Should().Be(PaymentStatus.Pending, "reconciliation only reports");
        (await env.WithDbAsync(db => db.Payouts.SingleAsync(p => p.Id == payoutRow.TransactionId))).Status.Should().Be(PaymentStatus.Pending, "payouts are not changed either");
    }

    [Fact]
    public async Task Reconciliation_skips_when_another_instance_holds_the_lock()
    {
        await using var connection = new NpgsqlConnection(env.ConnectionString);
        await connection.OpenAsync();
        await using (var acquire = new NpgsqlCommand("SELECT pg_advisory_lock(@k)", connection))
        {
            acquire.Parameters.AddWithValue("k", WorkerHost::Platform.Worker.Jobs.ReconciliationJob.AdvisoryLockKey);
            await acquire.ExecuteScalarAsync();
        }

        await using var worker = new WorkerHarness(env, new ProviderCallCounter(), new WebhookReceiver());
        await worker.Reconciliation.RunOnceAsync(CancellationToken.None);

        worker.Reconciliation.LastRunId.Should().BeNull();
    }

    [Fact]
    public async Task Status_change_writes_an_outbox_message_that_is_delivered_once_with_a_valid_signature()
    {
        using var tenant = await env.CreateTenantAsync();
        const string secret = "tenant-webhook-secret-for-tests";
        await env.Api.Services.GetRequiredServiceAsync<TenantService>().SetWebhookAsync(
            tenant.TenantId, new Uri("https://tenant.example/webhooks"), secret, env.Api.Services.GetRequiredServiceAsync<SecretProtector>(), CancellationToken.None);
        var reference = NewReference("HOOK");

        using var created = await tenant.CreateAsync("/v1/payments", Body(reference));
        await WaitForAsync(async () => (await PaymentAsync(tenant.TenantId, reference)).Status == PaymentStatus.Succeeded);
        var message = await env.WithDbAsync(db => db.OutboxMessages.SingleAsync(m => m.TenantId == tenant.TenantId));
        message.EventType.Should().Be("payment.succeeded");
        message.Status.Should().Be(OutboxStatus.Pending);

        var receiver = new WebhookReceiver();
        await using var first = new WorkerHarness(env, new ProviderCallCounter(), receiver);
        await using var second = new WorkerHarness(env, new ProviderCallCounter(), receiver);
        await Task.WhenAll(first.Outbox.RunOnceAsync(CancellationToken.None), second.Outbox.RunOnceAsync(CancellationToken.None));

        var delivered = receiver.Received.Where(r => r.Body.Contains(reference, StringComparison.Ordinal)).ToList();
        delivered.Should().ContainSingle();
        var (request, body) = delivered[0];
        request.RequestUri.Should().Be(new Uri("https://tenant.example/webhooks"));
        request.Headers.GetValues("X-PayBridge-Event-Id").Single().Should().Be(message.Id.ToString());
        VerifySignature(request.Headers.GetValues("X-PayBridge-Signature").Single(), body, secret).Should().BeTrue();
        body.Should().Contain("\"status\":\"Succeeded\"");
        (await env.WithDbAsync(db => db.OutboxMessages.SingleAsync(m => m.Id == message.Id))).Status.Should().Be(OutboxStatus.Sent);
    }

    [Fact]
    public async Task Failing_webhook_is_retried_with_backoff_and_marked_dead_after_eight_attempts()
    {
        using var tenant = await env.CreateTenantAsync();
        await env.Api.Services.GetRequiredServiceAsync<TenantService>().SetWebhookAsync(
            tenant.TenantId, new Uri("https://tenant.example/down"), "s3cret-value-123", env.Api.Services.GetRequiredServiceAsync<SecretProtector>(), CancellationToken.None);
        var reference = NewReference("DEAD");
        using var created = await tenant.CreateAsync("/v1/payments", Body(reference));
        await WaitForAsync(async () => (await PaymentAsync(tenant.TenantId, reference)).Status == PaymentStatus.Succeeded);

        var receiver = new WebhookReceiver { Respond = HttpStatusCode.InternalServerError };
        await using var worker = new WorkerHarness(env, new ProviderCallCounter(), receiver);
        var observedDelays = new List<TimeSpan>();
        for (var i = 0; i < 40 && receiver.Received.Count(r => r.Body.Contains(reference, StringComparison.Ordinal)) < 8; i++)
        {
            await worker.Outbox.RunOnceAsync(CancellationToken.None);
            var m = await env.WithDbAsync(db => db.OutboxMessages.SingleAsync(x => x.TenantId == tenant.TenantId));
            if (m.Status == OutboxStatus.Pending && m.Attempts > observedDelays.Count)
            {
                observedDelays.Add(m.NextAttemptAt - DateTimeOffset.UtcNow);
            }

            await Task.Delay(140);
        }

        var message = await env.WithDbAsync(db => db.OutboxMessages.SingleAsync(m => m.TenantId == tenant.TenantId));
        message.Status.Should().Be(OutboxStatus.Dead);
        message.Attempts.Should().Be(OutboxMessage.MaxAttempts);
        message.LastError.Should().Be("HTTP 500");
        receiver.Received.Count(r => r.Body.Contains(reference, StringComparison.Ordinal)).Should().Be(OutboxMessage.MaxAttempts);

        await worker.Outbox.RunOnceAsync(CancellationToken.None);
        receiver.Received.Count(r => r.Body.Contains(reference, StringComparison.Ordinal)).Should().Be(OutboxMessage.MaxAttempts, "dead messages are not retried");
    }

    [Fact]
    public async Task Dashboard_refresh_updates_the_daily_summary_view()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference("DASH");
        using (var created = await tenant.CreateAsync("/v1/payments", Body(reference)))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        await WaitForAsync(async () => (await PaymentAsync(tenant.TenantId, reference)).Status == PaymentStatus.Succeeded);
        await using var worker = new WorkerHarness(env, new ProviderCallCounter(), new WebhookReceiver());
        await worker.Dashboard.RunOnceAsync(CancellationToken.None);

        var rows = await env.WithDbAsync(db => db.Database
            .SqlQuery<long>($"SELECT payment_count AS \"Value\" FROM daily_payment_summary WHERE tenant_id = {tenant.TenantId} AND status = 'Succeeded'")
            .ToListAsync());
        rows.Should().ContainSingle().Which.Should().Be(1);
    }

    [Fact]
    public void Backoff_doubles_per_attempt()
    {
        var delays = Enumerable.Range(1, 8).Select(a => Webhooks.Backoff(TimeSpan.FromSeconds(30), a)).ToList();

        delays.Should().Equal(
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(240),
            TimeSpan.FromSeconds(480), TimeSpan.FromSeconds(960), TimeSpan.FromSeconds(1920), TimeSpan.FromSeconds(3840));
    }

    private static bool VerifySignature(string header, string body, string secret)
    {
        var parts = header.Split(',').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{parts["t"]}.{body}")));
        var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(long.Parse(parts["t"], CultureInfo.InvariantCulture));
        return parts["v1"] == expected && age < TimeSpan.FromMinutes(5);
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 100 && !await condition(); i++)
        {
            await Task.Delay(50);
        }
    }
}

internal static class ServiceProviderTestExtensions
{
    public static T GetRequiredServiceAsync<T>(this IServiceProvider services)
        where T : notnull =>
        (T)(services.GetService(typeof(T)) ?? throw new InvalidOperationException(typeof(T).Name));
}
