using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class NetworkEventRepository : INetworkEventRepository
{
    private readonly IDbConnectionFactory _db;

    public NetworkEventRepository(IDbConnectionFactory db) => _db = db;

    public async Task InsertAsync(NetworkEvent evt, CancellationToken ct = default)
    {
        const string sql = """
            INSERT INTO networkevents (EventType, Stan, ResponseCode, OccurredUtc, ReceivedAt)
            VALUES (@EventType, @Stan, @ResponseCode, @OccurredUtc, CURRENT_TIMESTAMP())
            """;

        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, evt);
    }
}
