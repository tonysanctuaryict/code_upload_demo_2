using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class TerminalRepository : ITerminalRepository
{
    private readonly IDbConnectionFactory _db;

    public TerminalRepository(IDbConnectionFactory db) => _db = db;

    public async Task<Terminal?> GetByTerminalIdAndMerchantAsync(string terminalId, int merchantId)
    {
        const string sql = """
            SELECT * FROM terminals
            WHERE TerminalId = @terminalId AND MerchantId = @merchantId and Status = 'active'
            LIMIT 1
            """;

        using var conn = _db.CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<Terminal>(sql, new { terminalId, merchantId });
    }
}
