using MyDebit.Application.Services;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace MyDebit.Infrastructure.Services;

public class RedisRequestLockService : IRequestLockService
{
    private static readonly TimeSpan Expiry = TimeSpan.FromSeconds(30);

    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<RedisRequestLockService> _logger;

    public RedisRequestLockService(
        IConnectionMultiplexer redis,
        ILogger<RedisRequestLockService> logger)
    {
        _redis  = redis;
        _logger = logger;
    }

    public async Task<bool> TryAcquireAsync(string lockKey)
    {
        try
        {
            var db = _redis.GetDatabase();
            return await db.StringSetAsync(lockKey, "1", Expiry, When.NotExists);
        }
        catch (RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "Redis unavailable — request lock skipped for key {Key}", lockKey);
            return true; // fail-open: allow the request through
        }
    }

    public async Task ReleaseAsync(string lockKey)
    {
        try
        {
            var db = _redis.GetDatabase();
            await db.KeyDeleteAsync(lockKey);
        }
        catch (RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "Redis unavailable — lock release skipped for key {Key}", lockKey);
        }
    }

    public async Task<bool> ExistsAsync(string key)
    {
        try
        {
            var db = _redis.GetDatabase();
            return await db.KeyExistsAsync(key);
        }
        catch (RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "Redis unavailable — dedup check skipped for key {Key}", key);
            return false; // fail-open: allow the request through
        }
    }

    public async Task SetWithTtlAsync(string key, TimeSpan ttl)
    {
        try
        {
            var db = _redis.GetDatabase();
            await db.StringSetAsync(key, "1", ttl);
        }
        catch (RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "Redis unavailable — dedup marker not set for key {Key}", key);
        }
    }
}
