using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class ReconciliationRepository : IReconciliationRepository
{
    private readonly IDbConnectionFactory _db;

    public ReconciliationRepository(IDbConnectionFactory db) => _db = db;

    public async Task InsertAsync(Reconciliation reconciliation, CancellationToken ct = default)
    {
        const string sql = """
            INSERT INTO reconciliations (Stan, SettlementDate, ResponseCode, ReceivedAt)
            VALUES (@Stan, @SettlementDate, @ResponseCode, CURRENT_TIMESTAMP())
            """;

        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, reconciliation);
    }
}
