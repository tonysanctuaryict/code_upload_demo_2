using MyDebit.Application.Services;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;
using MyDebit.Infrastructure.Kafka;
using MyDebit.Infrastructure.Repositories;
using MyDebit.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace MyDebit.Infrastructure;

public static class InfrastructureServiceExtensions
{
    public static IServiceCollection AddInfrastructureServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Database
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is missing.");

        services.AddSingleton<IDbConnectionFactory>(_ => new MySqlConnectionFactory(connectionString));

        // Repositories
        services.AddScoped<ITransactionRepository, TransactionRepository>();
        services.AddScoped<IMerchantRepository, MerchantRepository>();
        services.AddScoped<ITerminalRepository, TerminalRepository>();
        services.AddScoped<IIsoMessageRepository, IsoMessageRepository>();
        services.AddScoped<IEventOutboxRepository, EventOutboxRepository>();
        services.AddScoped<IIdempotencyKeyRepository, IdempotencyKeyRepository>();
        services.AddScoped<ITransactionAuditLogRepository, TransactionAuditLogRepository>();
        services.AddScoped<INetworkKeyRepository, NetworkKeyRepository>();
        services.AddScoped<ICutoverRepository, CutoverRepository>();
        services.AddScoped<IReconciliationRepository, ReconciliationRepository>();
        services.AddScoped<INetworkEventRepository, NetworkEventRepository>();
        services.AddScoped<IMonitorEventRepository, MonitorEventRepository>();

        // Services
        services.AddSingleton<IChecksumService, ChecksumService>();
        services.AddSingleton<ICardHashService, CardHashService>();
        services.AddSingleton<IFieldEncryptionService, AesFieldEncryptionService>();

        // Redis — STAN generation (replaces DB-based GenerateUniqueStanAsync)
        var redisConnStr = configuration["Redis:ConnectionString"]
            ?? throw new InvalidOperationException("Redis:ConnectionString is not configured.");
        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var redisConfig = ConfigurationOptions.Parse(redisConnStr);
            redisConfig.AbortOnConnectFail = false;     // retry in background; don't crash on startup
            redisConfig.ConnectRetry       = 5;
            redisConfig.ReconnectRetryPolicy = new ExponentialRetry(5000);
            return ConnectionMultiplexer.Connect(redisConfig);
        });
        services.AddSingleton<IStanGeneratorService, RedisStanGeneratorService>();
        services.AddSingleton<IRequestLockService, RedisRequestLockService>();

        // Kafka
        services.Configure<KafkaOptions>(opt => configuration.GetSection("Kafka").Bind(opt));
        services.AddSingleton<IKafkaProducerService, KafkaProducerService>();

        // HTTP client for webhook delivery
        services.AddHttpClient("webhook", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        return services;
    }
}
