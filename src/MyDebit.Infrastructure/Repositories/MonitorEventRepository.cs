using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class MonitorEventRepository : IMonitorEventRepository
{
    private readonly IDbConnectionFactory _db;

    public MonitorEventRepository(IDbConnectionFactory db) => _db = db;

    public async Task InsertAsync(MonitorEvent evt, CancellationToken ct = default)
    {
        const string sql = """
            INSERT INTO monitorevents (TopicName, EventType, Stan, RawPayload, ReceivedAt)
            VALUES (@TopicName, @EventType, @Stan, @RawPayload, UTC_TIMESTAMP())
            """;

        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, evt);
    }
}
