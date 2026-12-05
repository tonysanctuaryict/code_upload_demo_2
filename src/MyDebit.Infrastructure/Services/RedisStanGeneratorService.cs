using StackExchange.Redis;
using Microsoft.Extensions.Logging;

namespace MyDebit.Infrastructure.Services;

/// <summary>
/// Generates 6-digit STANs using Redis INCR for atomicity and speed.
///
/// Key pattern : stan:daily:{yyyyMMdd}   (UTC date)
/// TTL         : 25 hours from first use — ensures the key expires after day boundary
/// Range       : 000001 → 999999, then wraps back to 000001
///
/// This replaces the DB-based GenerateUniqueStanAsync() and eliminates the
/// database round-trip on every transaction.
/// </summary>
public sealed class RedisStanGeneratorService : IStanGeneratorService
{
    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<RedisStanGeneratorService> _logger;

    public RedisStanGeneratorService(
        IConnectionMultiplexer redis,
        ILogger<RedisStanGeneratorService> logger)
    {
        _redis = redis;
        _logger = logger;
    }

    public async Task<string> GenerateAsync(CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var key = $"stan:daily:{DateTime.UtcNow:yyyyMMdd}";

        long counter;
        try
        {
            // Atomic increment — safe under concurrent workers
            counter = await db.StringIncrementAsync(key);

            // Set TTL only on the very first increment for this day's key
            if (counter == 1)
                await db.KeyExpireAsync(key, TimeSpan.FromHours(25));
        }
        catch (RedisConnectionException ex)
        {
            // Redis temporarily unavailable — fall back to a local random STAN
            _logger.LogWarning(ex, "Redis unavailable, using fallback random STAN");
            return Random.Shared.Next(1, 1_000_000).ToString("D6");
        }

        // Map to 1-999999 range (wrap-around at 1 million)
        var stanNum = (int)(counter % 1_000_000);
        if (stanNum == 0) stanNum = 1;

        var stan = stanNum.ToString("D6");
        _logger.LogDebug("Generated STAN {Stan} (counter={Counter}, key={Key})", stan, counter, key);
        return stan;
    }
}
