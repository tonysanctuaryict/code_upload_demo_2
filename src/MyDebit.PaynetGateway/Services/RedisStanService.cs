using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace MyDebit.PaynetGateway.Services;

/// <summary>
/// Generates 6-digit STANs using the same Redis key as MyDebit.Worker's RedisStanGeneratorService,
/// ensuring globally unique STANs across all services.
///
/// Key pattern : stan:daily:{yyyyMMdd}   (UTC date, shared with Worker)
/// TTL         : 25 hours from first use
/// Range       : 000001 → 999999, wraps to 000001
///
/// Standalone copy — intentionally not referencing MyDebit.Infrastructure.
/// </summary>
public sealed class RedisStanService
{
    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<RedisStanService> _logger;

    public RedisStanService(IConnectionMultiplexer redis, ILogger<RedisStanService> logger)
    {
        _redis  = redis;
        _logger = logger;
    }

    public async Task<string> NextAsync(CancellationToken ct = default)
    {
        var db  = _redis.GetDatabase();
        var key = $"stan:daily:{DateTime.UtcNow:yyyyMMdd}";

        long counter;
        try
        {
            counter = await db.StringIncrementAsync(key);
            if (counter == 1)
                await db.KeyExpireAsync(key, TimeSpan.FromHours(25));
        }
        catch (RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "[STAN] Redis unavailable, using fallback random STAN");
            return Random.Shared.Next(1, 1_000_000).ToString("D6");
        }

        var stanNum = (int)(counter % 1_000_000);
        if (stanNum == 0) stanNum = 1;
        return stanNum.ToString("D6");
    }
}
