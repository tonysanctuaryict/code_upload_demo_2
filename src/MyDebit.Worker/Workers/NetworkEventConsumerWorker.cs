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
/// Consumes network.events → persists all network management lifecycle events to networkevents table.
/// Covers logon, echo, cutover, reconciliation acknowledgements, and logoff.
/// </summary>
public class NetworkEventConsumerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly KafkaOptions _kafkaOptions;
    private readonly ILogger<NetworkEventConsumerWorker> _logger;

    public NetworkEventConsumerWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<KafkaOptions> kafkaOptions,
        ILogger<NetworkEventConsumerWorker> logger)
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
            GroupId          = $"{_kafkaOptions.ConsumerGroupId}-network-events",
            AutoOffsetReset  = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(config).Build();
        consumer.Subscribe(KafkaTopics.NetworkEvents);
        await Task.Yield();

        _logger.LogInformation("NetworkEventConsumerWorker started, listening on {Topic}", KafkaTopics.NetworkEvents);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var consumeResult = consumer.Consume(stoppingToken);
                if (consumeResult?.Message is null) continue;

                var evt = JsonSerializer.Deserialize<NetworkManagementEvent>(consumeResult.Message.Value);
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
                _logger.LogError(ex, "Error processing network.events event");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        consumer.Close();
    }

    internal async Task ProcessAsync(NetworkManagementEvent evt, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<INetworkEventRepository>();

        var entity = new NetworkEvent
        {
            EventType    = evt.EventType,
            Stan         = evt.Stan,
            ResponseCode = evt.ResponseCode,
            OccurredUtc  = evt.OccurredUtc,
        };

        await repo.InsertAsync(entity, ct);

        _logger.LogInformation("NetworkEvent stored EventType={Type} STAN={Stan}", evt.EventType, evt.Stan);
    }
}
