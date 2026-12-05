using MyDebit.Contracts;
using MyDebit.Contracts.Events;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Kafka;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace MyDebit.Worker.Workers;

/// <summary>
/// Consumes audit.events topic and persists them to the database.
/// </summary>
public class AuditLogConsumerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly KafkaOptions _kafkaOptions;
    private readonly ILogger<AuditLogConsumerWorker> _logger;

    public AuditLogConsumerWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<KafkaOptions> kafkaOptions,
        ILogger<AuditLogConsumerWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _kafkaOptions = kafkaOptions.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = _kafkaOptions.BootstrapServers,
            GroupId = $"{_kafkaOptions.ConsumerGroupId}-audit",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(config).Build();
        consumer.Subscribe(KafkaTopics.AuditEvents);
        await Task.Yield(); // yield to host so remaining workers can start

        _logger.LogInformation("AuditLogConsumerWorker started, listening on {Topic}", KafkaTopics.AuditEvents);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var consumeResult = consumer.Consume(stoppingToken);
                if (consumeResult?.Message is null) continue;

                var evt = JsonSerializer.Deserialize<AuditEvent>(consumeResult.Message.Value);
                if (evt is not null)
                {
                    _logger.LogInformation("[AUDIT] Entity={Entity} Action={Action} Id={Id}",
                        evt.Entity, evt.Action, evt.EntityId);

                    using var scope = _scopeFactory.CreateScope();
                    var auditRepo = scope.ServiceProvider.GetRequiredService<ITransactionAuditLogRepository>();
                    var txnRepo   = scope.ServiceProvider.GetRequiredService<ITransactionRepository>();

                    // Enrich with denormalised transaction fields so the audit log is self-contained.
                    Transaction? txn = null;
                    if (!string.IsNullOrEmpty(evt.TransactionUUID))
                        txn = await txnRepo.GetByUuidAsync(evt.TransactionUUID);

                    // PCI-DSS: the repository's ScrubPan step is a final safety net,
                    // but no caller should place raw PAN/CVV/PIN in the Data field.
                    await auditRepo.InsertAsync(new TransactionAuditLog
                    {
                        Entity                = evt.Entity,
                        EntityId              = evt.EntityId,
                        TransactionId         = txn?.Id,
                        TransactionUUID       = evt.TransactionUUID,
                        Action                = evt.Action,
                        Data                  = evt.Data ?? "{}",
                        MerchantId            = txn?.MerchantId,
                        MerchantTransactionId = txn?.MerchantTransactionId,
                        OrderReference        = txn?.OrderReference,
                        CreatedOn             = evt.OccurredOn
                    });
                }

                consumer.Commit(consumeResult);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing audit event");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }

        consumer.Close();
    }
}
