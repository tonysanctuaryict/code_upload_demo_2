using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class EventOutboxRepository : IEventOutboxRepository
{
    private readonly IDbConnectionFactory _db;

    public EventOutboxRepository(IDbConnectionFactory db) => _db = db;

    public async Task<long> InsertAsync(EventOutbox outbox)
    {
        const string sql = """
            INSERT INTO eventoutbox
                (EventOutboxUUID, TransactionId, AggregateId, EventType, Payload, Status, RetryCount, CreatedOn)
            VALUES
                (@EventOutboxUUID, @TransactionId, @AggregateId, @EventType, @Payload, @Status, @RetryCount, @CreatedOn);
            SELECT LAST_INSERT_ID();
            """;

        using var conn = _db.CreateConnection();
        return await conn.ExecuteScalarAsync<long>(sql, outbox);
    }

    public async Task<IEnumerable<EventOutbox>> GetPendingAsync(int batchSize = 50)
    {
        const string sql = """
            SELECT * FROM eventoutbox
            WHERE Status = 'PENDING' AND RetryCount < 5
            ORDER BY CreatedOn ASC
            LIMIT @batchSize
            """;

        using var conn = _db.CreateConnection();
        return await conn.QueryAsync<EventOutbox>(sql, new { batchSize });
    }

    public async Task MarkPublishedAsync(long id)
    {
        const string sql = """
            UPDATE eventoutbox
            SET Status = 'PUBLISHED', ProcessedOn = UTC_TIMESTAMP()
            WHERE Id = @id
            """;
        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, new { id });
    }

    public async Task MarkFailedAsync(long id)
    {
        const string sql = "UPDATE eventoutbox SET Status = 'FAILED' WHERE Id = @id";
        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, new { id });
    }

    public async Task IncrementRetryAsync(long id)
    {
        const string sql = "UPDATE eventoutbox SET RetryCount = RetryCount + 1 WHERE Id = @id";
        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, new { id });
    }
}
