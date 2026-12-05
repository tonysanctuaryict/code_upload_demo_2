using MyDebit.Application.Services;
using MyDebit.Contracts;
using MyDebit.Contracts.Events;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Kafka;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net.Http.Json;
using System.Text.Json;

namespace MyDebit.Worker.Workers;

/// <summary>
/// Consumes txn.completed → looks up the merchant's webhook URL → POSTs the result.
/// Retries up to <c>Merchant.WebhookRetryMax</c> times with exponential back-off.
/// </summary>
public class WebhookDeliveryWorker : BackgroundService
{
    private readonly IServiceScopeFactory  _scopeFactory;
    private readonly IHttpClientFactory    _httpClientFactory;
    private readonly KafkaOptions          _kafkaOptions;
    private readonly ILogger<WebhookDeliveryWorker> _logger;

    public WebhookDeliveryWorker(
        IServiceScopeFactory  scopeFactory,
        IHttpClientFactory    httpClientFactory,
        IOptions<KafkaOptions> kafkaOptions,
        ILogger<WebhookDeliveryWorker> logger)
    {
        _scopeFactory      = scopeFactory;
        _httpClientFactory = httpClientFactory;
        _kafkaOptions      = kafkaOptions.Value;
        _logger            = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = _kafkaOptions.BootstrapServers,
            GroupId          = $"{_kafkaOptions.ConsumerGroupId}-webhook",
            AutoOffsetReset  = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(config).Build();
        consumer.Subscribe(KafkaTopics.TxnCompleted);
        await Task.Yield(); // yield to host so remaining workers can start

        _logger.LogInformation("WebhookDeliveryWorker started, listening on {Topic}", KafkaTopics.TxnCompleted);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var cr = consumer.Consume(stoppingToken);
                if (cr?.Message is null) continue;

                var evt = JsonSerializer.Deserialize<TransactionCompletedEvent>(cr.Message.Value);
                if (evt is not null)
                    await DeliverAsync(evt, stoppingToken);

                consumer.Commit(cr);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error in WebhookDeliveryWorker");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        consumer.Close();
    }

    private async Task DeliverAsync(TransactionCompletedEvent evt, CancellationToken ct)
    {
        using var scope      = _scopeFactory.CreateScope();
        var txnRepo          = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();
        var merchantRepo     = scope.ServiceProvider.GetRequiredService<IMerchantRepository>();

        var txn = await txnRepo.GetByUuidAsync(evt.TransactionUUID);
        if (txn?.MerchantId is null) return;

        var merchant = await merchantRepo.GetByIdAsync(txn.MerchantId.Value);
        if (merchant?.WebhookUrl is null)
        {
            _logger.LogDebug("No webhook URL for merchant {Id}", txn.MerchantId);
            return;
        }

        // Compute HMAC-SHA256 callback checksum so the merchant can verify authenticity.
        // Payload: merchantCode + merchantTransactionId + transactionUUID + status + responseCode
        var checksumService  = scope.ServiceProvider.GetRequiredService<IChecksumService>();
        var checksumPayload  = $"{merchant.MerchantCode}{txn.MerchantTransactionId}{evt.TransactionUUID}{evt.Status}{evt.ResponseCode}{merchant.MerchantSecret}";
        var callbackChecksum = checksumService.Compute(checksumPayload, merchant.MerchantSecret);

        var payload = new
        {
            transactionUUID       = evt.TransactionUUID,
            transactionNo         = evt.TransactionNo,
            merchantTransactionId = txn.MerchantTransactionId,
            orderReference        = txn.OrderReference,
            status                = evt.Status,
            responseCode          = evt.ResponseCode,
            approvalCode          = evt.ApprovalCode,
            completedOn           = evt.CompletedOn,
            merchantCode          = merchant.MerchantCode,
            checksum              = callbackChecksum
        };

        var maxRetries = merchant.WebhookRetryMax ?? 3;

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                var http = _httpClientFactory.CreateClient("webhook");
                using var response = await http.PostAsJsonAsync(merchant.WebhookUrl, payload, ct);

                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation("Webhook delivered for {UUID} → {Url} (attempt {A})",
                        evt.TransactionUUID, merchant.WebhookUrl, attempt);
                    return;
                }

                _logger.LogWarning("Webhook attempt {A}/{Max} returned HTTP {Status}",
                    attempt, maxRetries, (int)response.StatusCode);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Webhook attempt {A}/{Max} threw exception", attempt, maxRetries);
            }

            if (attempt < maxRetries)
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct); // 2 s, 4 s, ...
        }

        _logger.LogError("Webhook delivery permanently failed after {Max} attempts for {UUID}",
            maxRetries, evt.TransactionUUID);
    }
}
