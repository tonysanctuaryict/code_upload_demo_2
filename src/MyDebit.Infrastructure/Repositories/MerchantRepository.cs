using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class MerchantRepository : IMerchantRepository
{
    private readonly IDbConnectionFactory _db;

    public MerchantRepository(IDbConnectionFactory db) => _db = db;

    public async Task<Merchant?> GetByCodeAsync(string merchantCode)
    {
        const string sql = "SELECT * FROM merchants WHERE MerchantCode = @code LIMIT 1";
        using var conn = _db.CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<Merchant>(sql, new { code = merchantCode });
    }

    public async Task<Merchant?> GetByIdAsync(int id)
    {
        const string sql = "SELECT * FROM merchants WHERE Id = @id LIMIT 1";
        using var conn = _db.CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<Merchant>(sql, new { id });
    }
}
