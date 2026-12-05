using MyDebit.Application.Services;
using MyDebit.Contracts;
using MyDebit.Contracts.Events;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Kafka;
using MyDebit.Infrastructure.Services;
using MyDebit.ISO8583.Models;
using MyDebit.ISO8583.Services;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace MyDebit.Worker.Workers;

/// <summary>
/// Consumes txn.request → builds ISO 0200 → saves isomessages → publishes iso.request
/// </summary>
public class TxnRequestConsumerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IKafkaProducerService _producer;
    private readonly IIsoService _isoService;
    private readonly IFieldEncryptionService _fieldEncryption;
    private readonly IStanGeneratorService _stanGenerator;
    private readonly KafkaOptions _kafkaOptions;
    private readonly ILogger<TxnRequestConsumerWorker> _logger;

    public TxnRequestConsumerWorker(
        IServiceScopeFactory scopeFactory,
        IKafkaProducerService producer,
        IIsoService isoService,
        IFieldEncryptionService fieldEncryption,
        IStanGeneratorService stanGenerator,
        IOptions<KafkaOptions> kafkaOptions,
        ILogger<TxnRequestConsumerWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _producer = producer;
        _isoService = isoService;
        _fieldEncryption = fieldEncryption;
        _stanGenerator = stanGenerator;
        _kafkaOptions = kafkaOptions.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = _kafkaOptions.BootstrapServers,
            GroupId = $"{_kafkaOptions.ConsumerGroupId}-txn-request",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(config).Build();
        consumer.Subscribe(KafkaTopics.TxnRequest);
        await Task.Yield(); // yield to host so remaining workers can start

        _logger.LogInformation("TxnRequestConsumerWorker started, listening on {Topic}", KafkaTopics.TxnRequest);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var consumeResult = consumer.Consume(stoppingToken);
                if (consumeResult?.Message is null) continue;

                TransactionRequestEvent? evt;
                try
                {
                    evt = JsonSerializer.Deserialize<TransactionRequestEvent>(consumeResult.Message.Value);
                }
                catch (JsonException jex)
                {
                    _logger.LogError(jex,
                        "Skipping undeserializable txn.request message at offset {Offset}", consumeResult.Offset);
                    consumer.Commit(consumeResult);
                    continue;
                }

                if (evt is null)
                {
                    _logger.LogWarning("Received null TransactionRequestEvent, skipping.");
                    consumer.Commit(consumeResult);
                    continue;
                }

                _logger.LogInformation("Processing txn.request for {UUID}", evt.TransactionUUID);

                await ProcessAsync(evt, stoppingToken);
                consumer.Commit(consumeResult);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing txn.request");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        consumer.Close();
    }

    private async Task ProcessAsync(TransactionRequestEvent evt, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var txnRepo = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();
        var isoMsgRepo = scope.ServiceProvider.GetRequiredService<IIsoMessageRepository>();

        // Generate STAN via Redis INCR (atomic, daily key rotation)
        var stan = await _stanGenerator.GenerateAsync(ct);

        // Update transaction status → SENT and store STAN
        await txnRepo.UpdateStanAsync(evt.TransactionUUID, stan);
        await txnRepo.UpdateStatusAsync(evt.TransactionUUID, "SENT");

        // Decrypt card fields — stored encrypted in the outbox (PCI DSS)
        var pan    = _fieldEncryption.Decrypt(evt.Pan);
        var expiry = _fieldEncryption.Decrypt(evt.ExpiryYYMM);

        // Build ISO 0200
        var iso0200 = new Iso0200
        {
            MTI = "0200",
            DE2_PAN = pan,
            DE4_Amount = ((long)(evt.Amount * 100)).ToString("D12"),
            DE11_Stan = stan,
            DE14_Expiry = expiry,
            DE37_Reference = evt.OrderReference,
            DE41_TerminalId = evt.TerminalId ?? string.Empty,
            DE42_MerchantCode = evt.MerchantCode,
            DE49_Currency = CurrencyAlphaToNumeric(evt.Currency)
        };

        var (isoPayload, parsedJson) = _isoService.Build0200(iso0200);

        // Persist ISO message (without raw PAN — use masked placeholder for ParsedJson)
        var isoMessage = new IsoMessage
        {
            TransactionUUID = evt.TransactionUUID,
            IsoMessageUUID = Guid.NewGuid().ToString(),
            MTI = "0200",
            Direction = "OUTBOUND",
            Stan = stan,
            IsoPayload = $"0200|{stan}|{iso0200.DE4_Amount}",   // simplified: no PAN stored
            ParsedJson = BuildSafeParsedJson(iso0200),           // PAN excluded
            CreatedOn = DateTime.UtcNow
        };

        var isoId = await isoMsgRepo.InsertAsync(isoMessage);
        isoMessage.Id = isoId;

        // Look up TransactionId
        var txn = await txnRepo.GetByUuidAsync(evt.TransactionUUID);
        if (txn is not null)
        {
            isoMessage.TransactionId = txn.Id;
            // (Update not strictly needed since already inserted, but noted for consistency)
        }

        // Publish iso.request — PAN and Expiry are scrubbed from the Kafka payload (PCI DSS).
        // EncryptedPan/EncryptedExpiry (AES-256-GCM) are carried alongside so PaynetGateway
        // can decrypt and build the full binary ISO 8583 message for TCP transmission.
        var isoRequestEvent = new IsoRequestEvent(
            TransactionUUID: evt.TransactionUUID,
            Stan: stan,
            IsoPayload: _isoService.ScrubSensitiveFields(isoPayload),
            EncryptedPan: evt.Pan,
            EncryptedExpiry: evt.ExpiryYYMM,
            EncryptedTrack2Data: evt.EncryptedTrack2Data,
            MerchantNameLocation: evt.MerchantNameLocation
        );

        await _producer.PublishAsync(KafkaTopics.IsoRequest, evt.TransactionUUID, isoRequestEvent, ct);

        await _producer.PublishAsync(KafkaTopics.AuditEvents, evt.TransactionUUID,
            new AuditEvent("Transaction", evt.TransactionUUID, evt.TransactionUUID,
                "ISO_0200_SENT", $"{{\"stan\":\"{stan}\"}}", DateTime.UtcNow), ct);

        _logger.LogInformation("ISO 0200 sent for {UUID}, STAN={Stan}", evt.TransactionUUID, stan);
    }

    private static string BuildSafeParsedJson(Iso0200 msg)
    {
        // Never include DE2 PAN in persisted data
        var safe = new Dictionary<string, string>
        {
            ["MTI"]          = msg.MTI,
            ["DE4_Amount"]   = msg.DE4_Amount,
            ["DE11_Stan"]    = msg.DE11_Stan,
            ["DE14_Expiry"]  = "****",          // expiry also scrubbed
            ["DE37_Ref"]     = msg.DE37_Reference,
            ["DE42_Merchant"]= msg.DE42_MerchantCode,
            ["DE49_Currency"]= msg.DE49_Currency,
        };
        return System.Text.Json.JsonSerializer.Serialize(safe);
    }

    /// <summary>Converts ISO 4217 alpha-3 currency code to its numeric string equivalent.</summary>
    private static string CurrencyAlphaToNumeric(string alpha) => alpha.ToUpperInvariant() switch
    {
        "MYR" => "458",
        "USD" => "840",
        "EUR" => "978",
        "SGD" => "702",
        "GBP" => "826",
        _     => alpha   // passthrough if already numeric or unknown
    };
}
