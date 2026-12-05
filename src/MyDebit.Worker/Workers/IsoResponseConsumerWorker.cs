using MyDebit.Contracts;
using MyDebit.Contracts.Events;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Kafka;
using MyDebit.ISO8583.Services;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace MyDebit.Worker.Workers;

/// <summary>
/// Consumes iso.response → parses 0210 → updates transaction → saves isomessages → publishes txn.completed
/// </summary>
public class IsoResponseConsumerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IKafkaProducerService _producer;
    private readonly IIsoService _isoService;
    private readonly KafkaOptions _kafkaOptions;
    private readonly ILogger<IsoResponseConsumerWorker> _logger;

    public IsoResponseConsumerWorker(
        IServiceScopeFactory scopeFactory,
        IKafkaProducerService producer,
        IIsoService isoService,
        IOptions<KafkaOptions> kafkaOptions,
        ILogger<IsoResponseConsumerWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _producer = producer;
        _isoService = isoService;
        _kafkaOptions = kafkaOptions.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = _kafkaOptions.BootstrapServers,
            GroupId = $"{_kafkaOptions.ConsumerGroupId}-iso-response",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(config).Build();
        consumer.Subscribe(KafkaTopics.IsoResponse);
        await Task.Yield(); // yield to host so remaining workers can start

        _logger.LogInformation("IsoResponseConsumerWorker started, listening on {Topic}", KafkaTopics.IsoResponse);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var consumeResult = consumer.Consume(stoppingToken);
                if (consumeResult?.Message is null) continue;

                var evt = JsonSerializer.Deserialize<IsoResponseEvent>(consumeResult.Message.Value);
                if (evt is null)
                {
                    consumer.Commit(consumeResult);
                    continue;
                }

                _logger.LogInformation("Processing iso.response for {UUID}", evt.TransactionUUID);

                // Route by MTI: 0210 = purchase response, 0410 = reversal response
                var mti = evt.IsoPayload.Split('|')[0];
                if (mti == "0410")
                    await ProcessReversalResponseAsync(evt, stoppingToken);
                else
                    await ProcessAsync(evt, stoppingToken);

                consumer.Commit(consumeResult);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing iso.response");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        consumer.Close();
    }

    private async Task ProcessAsync(IsoResponseEvent evt, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var txnRepo = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();
        var isoMsgRepo = scope.ServiceProvider.GetRequiredService<IIsoMessageRepository>();

        // Parse ISO 0210
        var iso0210 = _isoService.Parse0210(evt.IsoPayload);

        // Determine final status
        var approved = iso0210.DE39_ResponseCode == "00";
        var finalStatus = approved ? "APPROVED" : "DECLINED";

        // Save ISO 0210 message
        var txn = await txnRepo.GetByUuidAsync(evt.TransactionUUID);
        var parsedJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            MTI = iso0210.MTI,
            DE11_Stan = iso0210.DE11_Stan,
            DE39_ResponseCode = iso0210.DE39_ResponseCode,
            DE38_ApprovalCode = iso0210.DE38_ApprovalCode
        });

        var isoMessage = new IsoMessage
        {
            TransactionId = txn?.Id,
            TransactionUUID = evt.TransactionUUID,
            IsoMessageUUID = Guid.NewGuid().ToString(),
            MTI = "0210",
            Direction = "INBOUND",
            Stan = iso0210.DE11_Stan,
            IsoPayload = evt.IsoPayload,
            ParsedJson = parsedJson,
            CreatedOn = DateTime.UtcNow
        };

        await isoMsgRepo.InsertAsync(isoMessage);

        // Update transaction status
        await txnRepo.UpdateStatusAsync(
            evt.TransactionUUID,
            finalStatus,
            responseCode: iso0210.DE39_ResponseCode,
            approvalCode: iso0210.DE38_ApprovalCode);

        // Publish txn.completed
        var completedEvent = new TransactionCompletedEvent(
            TransactionUUID: evt.TransactionUUID,
            TransactionNo: txn?.TransactionNo ?? string.Empty,
            Status: finalStatus,
            ResponseCode: iso0210.DE39_ResponseCode,
            ApprovalCode: iso0210.DE38_ApprovalCode,
            CompletedOn: DateTime.UtcNow
        );

        await _producer.PublishAsync(KafkaTopics.TxnCompleted, evt.TransactionUUID, completedEvent, ct);
        await _producer.PublishAsync(KafkaTopics.AuditEvents, evt.TransactionUUID,
            new AuditEvent("Transaction", evt.TransactionUUID, evt.TransactionUUID,
                finalStatus, $"{{\"responseCode\":\"{iso0210.DE39_ResponseCode}\"}}", DateTime.UtcNow), ct);

        _logger.LogInformation("Transaction {UUID} finalised as {Status}", evt.TransactionUUID, finalStatus);
    }

    // ── Reversal response (0410) ─────────────────────────────────────────────

    private async Task ProcessReversalResponseAsync(IsoResponseEvent evt, CancellationToken ct)
    {
        using var scope    = _scopeFactory.CreateScope();
        var txnRepo        = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();
        var isoMsgRepo     = scope.ServiceProvider.GetRequiredService<IIsoMessageRepository>();

        var iso0410 = _isoService.Parse0410(evt.IsoPayload);

        var approved    = iso0410.DE39_ResponseCode == "00";
        var finalStatus = approved ? "REVERSED" : "REVERSAL_FAILED";

        // Look up reversal transaction to get parent UUID
        var reversalTxn = await txnRepo.GetByUuidAsync(evt.TransactionUUID);
        var parsedJson  = System.Text.Json.JsonSerializer.Serialize(new
        {
            MTI               = iso0410.MTI,
            DE11_Stan         = iso0410.DE11_Stan,
            DE39_ResponseCode = iso0410.DE39_ResponseCode,
            DE38_ApprovalCode = iso0410.DE38_ApprovalCode
        });

        await isoMsgRepo.InsertAsync(new IsoMessage
        {
            TransactionId   = reversalTxn?.Id,
            TransactionUUID = evt.TransactionUUID,
            IsoMessageUUID  = Guid.NewGuid().ToString(),
            MTI             = "0410",
            Direction       = "INBOUND",
            Stan            = iso0410.DE11_Stan,
            IsoPayload      = evt.IsoPayload,
            ParsedJson      = parsedJson,
            CreatedOn       = DateTime.UtcNow
        });

        // Update reversal transaction
        await txnRepo.UpdateStatusAsync(
            evt.TransactionUUID,
            finalStatus,
            responseCode: iso0410.DE39_ResponseCode,
            approvalCode: iso0410.DE38_ApprovalCode);

        // If reversal succeeded, mark original transaction as REVERSED too
        if (approved && reversalTxn?.ParentTxnUUID is not null)
            await txnRepo.UpdateStatusAsync(reversalTxn.ParentTxnUUID, "REVERSED");

        // Publish txn.completed for the reversal (triggers webhook delivery)
        var completedEvent = new TransactionCompletedEvent(
            TransactionUUID: evt.TransactionUUID,
            TransactionNo:   reversalTxn?.TransactionNo ?? string.Empty,
            Status:          finalStatus,
            ResponseCode:    iso0410.DE39_ResponseCode,
            ApprovalCode:    iso0410.DE38_ApprovalCode,
            CompletedOn:     DateTime.UtcNow);

        await _producer.PublishAsync(KafkaTopics.TxnCompleted, evt.TransactionUUID, completedEvent, ct);
        await _producer.PublishAsync(KafkaTopics.AuditEvents, evt.TransactionUUID,
            new AuditEvent("Transaction", evt.TransactionUUID, evt.TransactionUUID,
                finalStatus, $"{{\"responseCode\":\"{iso0410.DE39_ResponseCode}\"}}", DateTime.UtcNow), ct);

        _logger.LogInformation("Reversal {UUID} finalised as {Status}", evt.TransactionUUID, finalStatus);
    }
}
