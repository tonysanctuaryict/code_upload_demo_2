using Confluent.Kafka;
using Confluent.Kafka.Admin;
using MyDebit.Contracts;
using MyDebit.PaynetGateway.Handlers;
using MyDebit.PaynetGateway.Mapping;
using MyDebit.PaynetGateway.Options;
using MyDebit.PaynetGateway.Services;
using MyDebit.PaynetGateway.Tcp;
using MyDebit.PaynetGateway.Workers;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<PaynetGatewayOptions>(
    builder.Configuration.GetSection("PaynetGateway"));

builder.Services.AddSingleton<IFieldDecryptionService, AesFieldDecryptionService>();

builder.Services.Configure<HsmOptions>(builder.Configuration.GetSection("Hsm"));
var hsmMode = builder.Configuration["Hsm:Mode"] ?? "Stub";
if (hsmMode.Equals("Real", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddSingleton<IHsmService, PayshieldHsmService>();
else
    builder.Services.AddSingleton<IHsmService, StubHsmService>();
builder.Services.AddSingleton<IMacService, MacService>();
builder.Services.AddSingleton<IsoPayloadMapper>();
builder.Services.AddSingleton<IsoResponseMapper>();
builder.Services.AddSingleton<PaynetLinkRouter>(sp =>
{
    var opts          = sp.GetRequiredService<IOptions<PaynetGatewayOptions>>().Value;
    var loggerFactory = sp.GetRequiredService<ILoggerFactory>();

    // Both links run at the same time: the listener for PayNet-initiated traffic, the client for
    // the outbound connection. PaynetGateway:OutboundLink picks which one carries transactions.
    var server = opts.ServerEnabled
        ? new PaynetLink(PaynetLinkSettings.ForServer(opts), loggerFactory.CreateLogger<PaynetLink>())
        : null;
    var client = opts.Client.Enabled
        ? new PaynetLink(PaynetLinkSettings.ForClient(opts), loggerFactory.CreateLogger<PaynetLink>())
        : null;

    return new PaynetLinkRouter(server, client, opts.OutboundLink,
        loggerFactory.CreateLogger<PaynetLinkRouter>());
});
builder.Services.AddSingleton<IPaynetLink>(sp => sp.GetRequiredService<PaynetLinkRouter>());
builder.Services.AddSingleton<NetworkManagementHandler>();
builder.Services.AddHostedService<PaynetGatewayWorker>();

var redisConnStr = builder.Configuration["Redis:ConnectionString"]
    ?? throw new InvalidOperationException("Redis:ConnectionString is not configured.");
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
{
    var opts = ConfigurationOptions.Parse(redisConnStr);
    opts.AbortOnConnectFail = false;
    opts.ConnectRetry = 5;
    opts.ReconnectRetryPolicy = new ExponentialRetry(5000);
    return ConnectionMultiplexer.Connect(opts);
});
builder.Services.AddSingleton<RedisStanService>();

var host = builder.Build();

if (builder.Configuration.GetValue<bool>("Hsm:ClearKeyOnStartup"))
{
    // One-shot: wipe the stale working key (Redis) before the TCP listener starts, so the
    // next New Key from PayNet imports into a keyless gateway. Remove Hsm__ClearKeyOnStartup
    // once the key has arrived — left set, every restart wipes it again.
    var startupLogger = host.Services.GetRequiredService<ILogger<Program>>();
    startupLogger.LogWarning("[HSM] Hsm:ClearKeyOnStartup=true — clearing persisted key reference. " +
                             "Remove this setting after the New Key arrives.");
    await host.Services.GetRequiredService<IHsmService>().ClearPersistedKeyAsync();
}

var bootstrapServers = builder.Configuration["PaynetGateway:BootstrapServers"]
    ?? throw new InvalidOperationException("PaynetGateway:BootstrapServers is not configured.");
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
