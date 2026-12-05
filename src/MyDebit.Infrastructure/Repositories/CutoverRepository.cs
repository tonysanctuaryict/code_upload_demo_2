using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class CutoverRepository : ICutoverRepository
{
    private readonly IDbConnectionFactory _db;

    public CutoverRepository(IDbConnectionFactory db) => _db = db;

    public async Task InsertAsync(Cutover cutover, CancellationToken ct = default)
    {
        const string sql = """
            INSERT INTO cutovers (MessageType, Stan, SettlementDate, ResponseCode, ReceivedAt)
            VALUES (@MessageType, @Stan, @SettlementDate, @ResponseCode, CURRENT_TIMESTAMP())
            """;

        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, cutover);
    }
}
