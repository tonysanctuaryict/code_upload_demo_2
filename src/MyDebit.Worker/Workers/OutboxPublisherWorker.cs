using MyDebit.Contracts;
using MyDebit.Contracts.Events;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace MyDebit.Worker.Workers;

/// <summary>
/// Polls eventoutbox table and publishes PENDING events to Kafka.
/// This implements the Transactional Outbox Pattern — API never writes directly to Kafka.
/// </summary>
public class OutboxPublisherWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IKafkaProducerService _producer;
    private readonly ILogger<OutboxPublisherWorker> _logger;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    public OutboxPublisherWorker(
        IServiceScopeFactory scopeFactory,
        IKafkaProducerService producer,
        ILogger<OutboxPublisherWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _producer = producer;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("OutboxPublisherWorker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PublishPendingEventsAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OutboxPublisherWorker");
            }

            await Task.Delay(PollInterval, stoppingToken);
        }
    }

    internal async Task PublishPendingEventsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var outboxRepo = scope.ServiceProvider.GetRequiredService<IEventOutboxRepository>();

        var pending = await outboxRepo.GetPendingAsync(batchSize: 50);

        foreach (var evt in pending)
        {
            try
            {
                // Deserialise to get the key (aggregate id)
                var key = evt.AggregateId ?? evt.Id.ToString();

                // Payload is already a serialized JSON string — use PublishRawAsync to avoid double-serialization
                await _producer.PublishRawAsync(evt.EventType, key, evt.Payload, ct);

                await outboxRepo.MarkPublishedAsync(evt.Id);
                _logger.LogDebug("Outbox event {Id} ({Type}) published.", evt.Id, evt.EventType);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to publish outbox event {Id}", evt.Id);
                await outboxRepo.IncrementRetryAsync(evt.Id);

                if (evt.RetryCount + 1 >= 5)
                    await outboxRepo.MarkFailedAsync(evt.Id);
            }
        }
    }
}
