using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MyDebit.Contracts;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Kafka;

namespace MyDebit.Worker.Workers;

/// <summary>
/// Subscribes to all 4 event topics and stores every message to monitorevents.
/// Provides a unified view of all system events for dashboard queries.
/// Stan and EventType are extracted best-effort from JSON — full payload is always stored.
/// </summary>
public class MonitorEventConsumerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly KafkaOptions _kafkaOptions;
    private readonly ILogger<MonitorEventConsumerWorker> _logger;

    public MonitorEventConsumerWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<KafkaOptions> kafkaOptions,
        ILogger<MonitorEventConsumerWorker> logger)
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
            GroupId          = $"{_kafkaOptions.ConsumerGroupId}-monitor",
            AutoOffsetReset  = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(config).Build();
        consumer.Subscribe(new[]
        {
            KafkaTopics.NetworkEvents,
            KafkaTopics.CutoverEvents,
            KafkaTopics.ReconciliationEvents,
            KafkaTopics.KeyManagement
        });
        await Task.Yield();

        _logger.LogInformation("MonitorEventConsumerWorker started, listening on {Topics}",
            $"{KafkaTopics.NetworkEvents}, {KafkaTopics.CutoverEvents}, {KafkaTopics.ReconciliationEvents}, {KafkaTopics.KeyManagement}");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var consumeResult = consumer.Consume(stoppingToken);
                if (consumeResult?.Message is null) continue;

                using var scope = _scopeFactory.CreateScope();
                var repo = scope.ServiceProvider.GetRequiredService<IMonitorEventRepository>();

                var entity = new MonitorEvent
                {
                    TopicName  = consumeResult.Topic,
                    EventType  = TryExtractString(consumeResult.Message.Value, "EventType"),
                    Stan       = TryExtractString(consumeResult.Message.Value, "Stan"),
                    RawPayload = consumeResult.Message.Value,
                };

                await repo.InsertAsync(entity, stoppingToken);
                consumer.Commit(consumeResult);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing monitor event");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        consumer.Close();
    }

    internal static string TryExtractString(string json, string propertyName)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(propertyName, out var el)
                ? el.GetString() ?? string.Empty
                : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
