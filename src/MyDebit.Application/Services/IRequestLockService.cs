namespace MyDebit.Application.Services;

public interface IRequestLockService
{
    /// Returns true if lock acquired (or Redis unavailable — fail-open).
    /// Returns false if the lock is already held by another in-flight request.
    Task<bool> TryAcquireAsync(string lockKey);
    Task ReleaseAsync(string lockKey);

    /// Returns true if the dedup marker key exists (duplicate detected).
    /// Returns false on Redis outage (fail-open).
    Task<bool> ExistsAsync(string key);

    /// Sets a dedup marker key with the given TTL. Fire-and-forget on Redis outage.
    Task SetWithTtlAsync(string key, TimeSpan ttl);
}
