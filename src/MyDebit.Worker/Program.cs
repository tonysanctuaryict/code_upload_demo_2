using Confluent.Kafka;
using Confluent.Kafka.Admin;
using MyDebit.Contracts;
using MyDebit.Infrastructure;
using MyDebit.Infrastructure.Kafka;
using MyDebit.ISO8583;
using MyDebit.Worker.Workers;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = Host.CreateApplicationBuilder(args);

// Infrastructure (DB + Kafka + Repositories + Services)
builder.Services.AddInfrastructureServices(builder.Configuration);

// ISO8583 engine
builder.Services.AddIso8583Services();

// OpenTelemetry tracing
var otlpEndpoint = builder.Configuration["OpenTelemetry:Endpoint"];
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("MyDebit.Worker"))
    .WithTracing(t =>
    {
        t.AddHttpClientInstrumentation();

        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
            t.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
        else
            t.AddConsoleExporter();
    });

// Background workers
builder.Services.AddHostedService<OutboxPublisherWorker>();
builder.Services.AddHostedService<TxnRequestConsumerWorker>();
builder.Services.AddHostedService<IsoResponseConsumerWorker>();
builder.Services.AddHostedService<AuditLogConsumerWorker>();
builder.Services.AddHostedService<ReversalConsumerWorker>();
builder.Services.AddHostedService<WebhookDeliveryWorker>();
builder.Services.AddHostedService<NewKeyConsumerWorker>();
builder.Services.AddHostedService<NetworkEventConsumerWorker>();
builder.Services.AddHostedService<CutoverConsumerWorker>();
builder.Services.AddHostedService<ReconciliationConsumerWorker>();
builder.Services.AddHostedService<MonitorEventConsumerWorker>();

var host = builder.Build();

var bootstrapServers = builder.Configuration["Kafka:BootstrapServers"]
    ?? throw new InvalidOperationException("Kafka:BootstrapServers is not configured.");
await EnsureKafkaTopicsAsync(bootstrapServers);

host.Run();

static async Task EnsureKafkaTopicsAsync(string bootstrapServers)
{
    using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = bootstrapServers }).Build();
    var specs = new[]
    {
        KafkaTopics.TxnRequest, KafkaTopics.IsoRequest, KafkaTopics.IsoResponse,
        KafkaTopics.TxnCompleted, KafkaTopics.TxnReversal, KafkaTopics.AuditEvents,
        KafkaTopics.PaynetIsoRequest, KafkaTopics.KeyManagement,
        KafkaTopics.NetworkEvents, KafkaTopics.CutoverEvents, KafkaTopics.ReconciliationEvents
    }.Select(t => new TopicSpecification { Name = t, NumPartitions = 1, ReplicationFactor = 1 }).ToList();

    try
    {
        await admin.CreateTopicsAsync(specs);
    }
    catch (CreateTopicsException ex)
    {
        foreach (var r in ex.Results.Where(r => r.Error.Code != ErrorCode.TopicAlreadyExists))
            Console.Error.WriteLine($"[KAFKA] Failed to create topic '{r.Topic}': {r.Error.Reason}");
    }
}

