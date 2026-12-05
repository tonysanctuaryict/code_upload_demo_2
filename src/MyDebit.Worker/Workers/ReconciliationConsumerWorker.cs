using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MyDebit.Contracts;
using MyDebit.Contracts.Events;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Kafka;

namespace MyDebit.Worker.Workers;

/// <summary>
/// Consumes reconciliation.events → persists Reconciliation records (0500/0510) to reconciliations table.
/// </summary>
public class ReconciliationConsumerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly KafkaOptions _kafkaOptions;
    private readonly ILogger<ReconciliationConsumerWorker> _logger;

    public ReconciliationConsumerWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<KafkaOptions> kafkaOptions,
        ILogger<ReconciliationConsumerWorker> logger)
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
            GroupId          = $"{_kafkaOptions.ConsumerGroupId}-reconciliation",
            AutoOffsetReset  = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(config).Build();
        consumer.Subscribe(KafkaTopics.ReconciliationEvents);
        await Task.Yield();

        _logger.LogInformation("ReconciliationConsumerWorker started, listening on {Topic}", KafkaTopics.ReconciliationEvents);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var consumeResult = consumer.Consume(stoppingToken);
                if (consumeResult?.Message is null) continue;

                var evt = JsonSerializer.Deserialize<ReconciliationEvent>(consumeResult.Message.Value);
                if (evt is null)
                {
                    consumer.Commit(consumeResult);
                    continue;
                }

                await ProcessAsync(evt, stoppingToken);
                consumer.Commit(consumeResult);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing reconciliation.events event");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        consumer.Close();
    }

    internal async Task ProcessAsync(ReconciliationEvent evt, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IReconciliationRepository>();

        var entity = new Reconciliation
        {
            Stan           = evt.Stan,
            SettlementDate = evt.SettlementDate,
            ResponseCode   = evt.ResponseCode,
        };

        await repo.InsertAsync(entity, ct);

        _logger.LogInformation("Reconciliation stored STAN={Stan} SettlementDate={Date}",
            evt.Stan, evt.SettlementDate);
    }
}
