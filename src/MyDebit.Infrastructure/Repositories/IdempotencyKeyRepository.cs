using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class IdempotencyKeyRepository : IIdempotencyKeyRepository
{
    private readonly IDbConnectionFactory _db;

    public IdempotencyKeyRepository(IDbConnectionFactory db) => _db = db;

    public async Task<IdempotencyKey?> GetAsync(string key, string merchantId)
    {
        const string sql = """
            SELECT * FROM idempotencykeys
            WHERE IdempotencyKey = @key AND MerchantId = @merchantId
            LIMIT 1
            """;
        using var conn = _db.CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<IdempotencyKey>(sql, new { key, merchantId });
    }

    public async Task InsertAsync(IdempotencyKey entry)
    {
        const string sql = """
            INSERT INTO idempotencykeys
                (IdempotencyKey, MerchantId, RequestHash, TransactionId, TransactionUUID, Response, CreatedOn)
            VALUES
                (@Key, @MerchantId, @RequestHash, @TransactionId, @TransactionUUID, @Response, @CreatedOn)
            """;
        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, entry);
    }

    public async Task UpdateResponseAsync(long id, string responseJson)
    {
        const string sql = "UPDATE idempotencykeys SET Response = @responseJson WHERE Id = @id";
        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, new { id, responseJson });
    }
}
