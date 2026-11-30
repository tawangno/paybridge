using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Platform.Core.Data;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Worker.Jobs;

/// <summary>
/// Delivers outbox messages to tenant webhooks with an HMAC signature. Failures retry with exponential
/// backoff; after <see cref="OutboxMessage.MaxAttempts"/> attempts the message is marked Dead.
/// </summary>
public sealed partial class OutboxDispatcher(
    WorkClaims claims,
    IDbContextFactory<AppReadOnlyDbContext> readContexts,
    SecretProtector protector,
    IHttpClientFactory httpClients,
    IOptions<WorkerOptions> options,
    TimeProvider clock,
    ILogger<OutboxDispatcher> logger) : PeriodicJob(options, clock, logger)
{
    public const string HttpClientName = "tenant-webhooks";

    private OutboxOptions Settings => Options.Outbox;

    protected override TimeSpan Interval => Settings.Interval;

    public override async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var batch = await claims.ClaimOutboxAsync(Settings.BatchSize, Settings.Lease, cancellationToken);
        foreach (var message in batch)
        {
            await DeliverAsync(message, cancellationToken);
        }
    }

    private async Task DeliverAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        string? url;
        string? encryptedSecret;
        await using (var db = await readContexts.CreateDbContextAsync(cancellationToken))
        {
            var tenant = await db.Tenants.Where(t => t.Id == message.TenantId)
                .Select(t => new { t.WebhookUrl, t.EncryptedWebhookSecret })
                .SingleOrDefaultAsync(cancellationToken);
            url = tenant?.WebhookUrl;
            encryptedSecret = tenant?.EncryptedWebhookSecret;
        }

        if (url is null || encryptedSecret is null)
        {
            await Fail(message, "Webhook not configured for tenant.", cancellationToken);
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url))
        {
            Content = new StringContent(message.PayloadJson, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(Webhooks.EventIdHeader, message.Id.ToString());
        request.Headers.Add(Webhooks.SignatureHeader, Webhooks.Sign(protector.Unprotect(encryptedSecret), message.PayloadJson, Clock.GetUtcNow()));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Settings.RequestTimeout);
        try
        {
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                await claims.MarkSentAsync(message.Id, cancellationToken);
                return;
            }

            await Fail(message, $"HTTP {(int)response.StatusCode}", cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            await Fail(message, ex is OperationCanceledException ? "Timeout" : $"Transport error ({((HttpRequestException)ex).HttpRequestError})", cancellationToken);
        }
    }

    private async Task Fail(OutboxMessage message, string error, CancellationToken cancellationToken)
    {
        var status = await claims.MarkFailedAsync(message.Id, message.Attempts, error, Settings.BaseDelay, cancellationToken);
        if (status == OutboxStatus.Dead)
        {
            LogDead(logger, message.Id, message.EventType, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventType}) is dead after max attempts: {Error}")]
    private static partial void LogDead(ILogger logger, Guid messageId, string eventType, string error);
}
