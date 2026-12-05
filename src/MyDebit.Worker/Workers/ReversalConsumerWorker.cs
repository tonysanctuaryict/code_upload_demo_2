using MyDebit.Contracts;
using MyDebit.Contracts.Events;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Kafka;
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
/// Consumes txn.reversal → builds ISO 0400 → saves isomessages → publishes iso.request.
/// </summary>
public class ReversalConsumerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IKafkaProducerService _producer;
    private readonly IIsoService _isoService;
    private readonly KafkaOptions _kafkaOptions;
    private readonly ILogger<ReversalConsumerWorker> _logger;

    public ReversalConsumerWorker(
        IServiceScopeFactory scopeFactory,
        IKafkaProducerService producer,
        IIsoService isoService,
        IOptions<KafkaOptions> kafkaOptions,
        ILogger<ReversalConsumerWorker> logger)
    {
        _scopeFactory  = scopeFactory;
        _producer      = producer;
        _isoService    = isoService;
        _kafkaOptions  = kafkaOptions.Value;
        _logger        = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = _kafkaOptions.BootstrapServers,
            GroupId          = $"{_kafkaOptions.ConsumerGroupId}-reversal",
            AutoOffsetReset  = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(config).Build();
        consumer.Subscribe(KafkaTopics.TxnReversal);
        await Task.Yield(); // yield to host so remaining workers can start

        _logger.LogInformation("ReversalConsumerWorker started, listening on {Topic}", KafkaTopics.TxnReversal);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var cr = consumer.Consume(stoppingToken);
                if (cr?.Message is null) continue;

                ReversalRequestEvent? evt;
                try
                {
                    evt = JsonSerializer.Deserialize<ReversalRequestEvent>(cr.Message.Value);
                }
                catch (JsonException jex)
                {
                    // Malformed payload (e.g. legacy double-serialized message) — skip and commit so
                    // the consumer does not get stuck retrying an unrecoverable message.
                    _logger.LogError(jex,
                        "Skipping undeserializable txn.reversal message at offset {Offset}", cr.Offset);
                    consumer.Commit(cr);
                    continue;
                }

                if (evt is null) { consumer.Commit(cr); continue; }

                _logger.LogInformation("Processing reversal for {UUID}", evt.ReversalUUID);
                await ProcessAsync(evt, stoppingToken);
                consumer.Commit(cr);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing txn.reversal");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        consumer.Close();
    }

    public async Task ProcessAsync(ReversalRequestEvent evt, CancellationToken ct)
    {
        using var scope   = _scopeFactory.CreateScope();
        var txnRepo       = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();
        var isoMsgRepo    = scope.ServiceProvider.GetRequiredService<IIsoMessageRepository>();

        // Generate unique STAN for this reversal
        var stan = await txnRepo.GenerateUniqueStanAsync();
        await txnRepo.UpdateStanAsync(evt.ReversalUUID, stan);
        await txnRepo.UpdateStatusAsync(evt.ReversalUUID, "SENT");

        // Build ISO 0400
        var iso0400 = new Iso0400
        {
            DE4_Amount                = evt.Amount.ToString("F2"),
            DE11_Stan                 = stan,
            DE14_Expiry               = evt.IsoExpiry ?? "9912",
            DE37_Reference            = evt.ReversalNo,
            DE38_OriginalApprovalCode = evt.OriginalApprovalCode ?? string.Empty,            DE41_TerminalId           = evt.TerminalId ?? string.Empty,            DE42_MerchantCode         = evt.MerchantCode,
            DE49_Currency             = CurrencyAlphaToNumeric(evt.Currency),
            DE90_OriginalData         = $"0200{(evt.OriginalStan ?? "000000").PadLeft(6, '0')}"
        };

        var (isoPayload, parsedJson) = _isoService.Build0400(iso0400);

        // Save outbound ISO 0400
        await isoMsgRepo.InsertAsync(new IsoMessage
        {
            TransactionUUID = evt.ReversalUUID,
            IsoMessageUUID  = Guid.NewGuid().ToString(),
            MTI             = "0400",
            Direction       = "OUTBOUND",
            Stan            = stan,
            IsoPayload      = isoPayload,
            ParsedJson      = parsedJson,
            CreatedOn       = DateTime.UtcNow
        });

        // Publish to iso.request — 0400 has no PAN, so no scrubbing needed.
        // PaynetGatewayWorker needs the expiry field to build the binary ISO 0400.
        await _producer.PublishAsync(
            KafkaTopics.IsoRequest,
            evt.ReversalUUID,
            new IsoRequestEvent(
                TransactionUUID: evt.ReversalUUID,
                Stan: stan,
                IsoPayload: isoPayload),
            ct);

        _logger.LogInformation("ISO 0400 published for reversal {UUID}", evt.ReversalUUID);
    }

    private static string CurrencyAlphaToNumeric(string alpha) => alpha.ToUpperInvariant() switch
    {
        "MYR" => "458",
        "USD" => "840",
        "EUR" => "978",
        "SGD" => "702",
        "GBP" => "826",
        _     => alpha
    };
}
