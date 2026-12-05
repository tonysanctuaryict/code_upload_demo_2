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
/// Consumes key.management → persists New Key metadata (KCV, usage, HSM status) to networkkeys table.
/// Raw TR-31 key block is never present in the event — PCI-DSS compliance enforced at gateway.
/// </summary>
public class NewKeyConsumerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly KafkaOptions _kafkaOptions;
    private readonly ILogger<NewKeyConsumerWorker> _logger;

    public NewKeyConsumerWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<KafkaOptions> kafkaOptions,
        ILogger<NewKeyConsumerWorker> logger)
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
            GroupId          = $"{_kafkaOptions.ConsumerGroupId}-key-management",
            AutoOffsetReset  = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(config).Build();
        consumer.Subscribe(KafkaTopics.KeyManagement);
        await Task.Yield();

        _logger.LogInformation("NewKeyConsumerWorker started, listening on {Topic}", KafkaTopics.KeyManagement);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var consumeResult = consumer.Consume(stoppingToken);
                if (consumeResult?.Message is null) continue;

                var evt = JsonSerializer.Deserialize<NewKeyEvent>(consumeResult.Message.Value);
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
                _logger.LogError(ex, "Error processing key.management event");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        consumer.Close();
    }

    private async Task ProcessAsync(NewKeyEvent evt, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<INetworkKeyRepository>();

        var key = new NetworkKey
        {
            Stan          = evt.Stan,
            KeyUsage      = evt.KeyUsage,
            CheckDigits   = evt.CheckDigits,
            KeyCheckValue = evt.KeyCheckValue,
            HsmStatus     = evt.HsmStatus,
        };

        await repo.InsertAsync(key, ct);

        _logger.LogInformation("New Key stored STAN={Stan} Usage={Usage} HSM={Status}",
            evt.Stan, evt.KeyUsage, evt.HsmStatus);
    }
}
