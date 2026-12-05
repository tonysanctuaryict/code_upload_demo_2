using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MyDebit.Infrastructure.Kafka;

public interface IKafkaProducerService
{
    /// <summary>Serializes <paramref name="message"/> to JSON then publishes to Kafka.</summary>
    Task PublishAsync<T>(string topic, string key, T message, CancellationToken ct = default);

    /// <summary>Publishes a pre-serialized JSON string directly — no extra serialization.</summary>
    Task PublishRawAsync(string topic, string key, string rawJson, CancellationToken ct = default);
}

public class KafkaProducerService : IKafkaProducerService, IDisposable
{
    private readonly IProducer<string, string> _producer;
    private readonly ILogger<KafkaProducerService> _logger;

    public KafkaProducerService(IOptions<KafkaOptions> options, ILogger<KafkaProducerService> logger)
    {
        _logger = logger;

        var config = new ProducerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            Acks = Acks.All,
            EnableIdempotence = true,
            MessageSendMaxRetries = 3,
            RetryBackoffMs = 500
        };

        _producer = new ProducerBuilder<string, string>(config).Build();
    }

    public async Task PublishAsync<T>(string topic, string key, T message, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(message);
        await SendAsync(topic, key, json, ct);
    }

    public Task PublishRawAsync(string topic, string key, string rawJson, CancellationToken ct = default)
        => SendAsync(topic, key, rawJson, ct);

    private async Task SendAsync(string topic, string key, string json, CancellationToken ct)
    {
        var kafkaMessage = new Message<string, string>
        {
            Key   = key,
            Value = json
        };

        var result = await _producer.ProduceAsync(topic, kafkaMessage, ct);
        _logger.LogDebug("Published to {Topic} [{Partition}@{Offset}]",
            topic, result.Partition, result.Offset);
    }

    public void Dispose() => _producer.Dispose();
}
