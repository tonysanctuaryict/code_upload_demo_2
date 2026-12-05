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
/// Consumes cutover.events → persists Cutover records (0800/0820/0821 S-70=201) to cutovers table.
/// </summary>
public class CutoverConsumerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly KafkaOptions _kafkaOptions;
    private readonly ILogger<CutoverConsumerWorker> _logger;

    public CutoverConsumerWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<KafkaOptions> kafkaOptions,
        ILogger<CutoverConsumerWorker> logger)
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
            GroupId          = $"{_kafkaOptions.ConsumerGroupId}-cutover",
            AutoOffsetReset  = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(config).Build();
        consumer.Subscribe(KafkaTopics.CutoverEvents);
        await Task.Yield();

        _logger.LogInformation("CutoverConsumerWorker started, listening on {Topic}", KafkaTopics.CutoverEvents);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var consumeResult = consumer.Consume(stoppingToken);
                if (consumeResult?.Message is null) continue;

                var evt = JsonSerializer.Deserialize<CutoverEvent>(consumeResult.Message.Value);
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
                _logger.LogError(ex, "Error processing cutover.events event");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        consumer.Close();
    }

    internal async Task ProcessAsync(CutoverEvent evt, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<ICutoverRepository>();

        var entity = new Cutover
        {
            MessageType    = evt.MessageType,
            Stan           = evt.Stan,
            SettlementDate = evt.SettlementDate,
            ResponseCode   = evt.ResponseCode,
        };

        await repo.InsertAsync(entity, ct);

        _logger.LogInformation("Cutover stored MessageType={Mti} STAN={Stan} SettlementDate={Date}",
            evt.MessageType, evt.Stan, evt.SettlementDate);
    }
}
