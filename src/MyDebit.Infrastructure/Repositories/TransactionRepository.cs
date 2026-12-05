using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class TransactionRepository : ITransactionRepository
{
    private readonly IDbConnectionFactory _db;

    public TransactionRepository(IDbConnectionFactory db) => _db = db;

    public async Task<long> InsertAsync(Transaction t)
    {
        const string sql = """
            INSERT INTO transactions
                (TransactionUUID, TransactionNo, MerchantId, TerminalId,
                 Amount, Currency, ProcessingCode, IsoMTI, Status,
                 IsoPAN, Bin, IsReversal, ParentTxnUUID,
                 MerchantTransactionId, OrderReference, CreatedOn)
            VALUES
                (@TransactionUUID, @TransactionNo, @MerchantId, @TerminalId,
                 @Amount, @Currency, @ProcessingCode, @IsoMTI, @Status,
                 @IsoPAN, @Bin, @IsReversal, @ParentTxnUUID,
                 @MerchantTransactionId, @OrderReference, @CreatedOn);
            SELECT LAST_INSERT_ID();
            """;

        using var conn = _db.CreateConnection();
        return await conn.ExecuteScalarAsync<long>(sql, t);
    }

    public async Task<Transaction?> GetByUuidAsync(string transactionUuid)
    {
        const string sql = "SELECT * FROM transactions WHERE TransactionUUID = @uuid LIMIT 1";
        using var conn = _db.CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<Transaction>(sql, new { uuid = transactionUuid });
    }

    public async Task UpdateStatusAsync(string transactionUuid, string status,
        string? responseCode = null, string? approvalCode = null)
    {
        const string sql = """
            UPDATE transactions
            SET Status = @status,
                ResponseCode = COALESCE(@responseCode, ResponseCode),
                ApprovalCode = COALESCE(@approvalCode, ApprovalCode),
                UpdatedOn = UTC_TIMESTAMP()
            WHERE TransactionUUID = @uuid
            """;

        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, new { uuid = transactionUuid, status, responseCode, approvalCode });
    }

    public async Task UpdateStanAsync(string transactionUuid, string stan)
    {
        const string sql = """
            UPDATE transactions SET IsoStan = @stan, UpdatedOn = UTC_TIMESTAMP()
            WHERE TransactionUUID = @uuid
            """;
        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, new { uuid = transactionUuid, stan });
    }

    public async Task<int> GetTodayCountAsync()
    {
        const string sql = "SELECT COUNT(*) FROM transactions WHERE DATE(CreatedOn + INTERVAL 8 HOUR) = DATE(UTC_TIMESTAMP() + INTERVAL 8 HOUR)";
        using var conn = _db.CreateConnection();
        return await conn.ExecuteScalarAsync<int>(sql);
    }

    public async Task UpdateTransactionNoAsync(long id, string transactionNo)
    {
        const string sql = "UPDATE transactions SET TransactionNo = @transactionNo, UpdatedOn = UTC_TIMESTAMP() WHERE Id = @id";
        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, new { id, transactionNo });
    }

    public async Task<Transaction?> GetReversalByParentUuidAsync(string parentTransactionUuid)
    {
        const string sql = """
            SELECT * FROM transactions
            WHERE ParentTxnUUID = @parentUuid AND IsReversal = 1
            ORDER BY CreatedOn DESC
            LIMIT 1
            """;
        using var conn = _db.CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<Transaction>(sql, new { parentUuid = parentTransactionUuid });
    }

    public async Task<Transaction?> FindDuplicatePurchaseAsync(int merchantId, string terminalId, string transactionId, string orderReference)
    {
        const string sql = """
            SELECT * FROM transactions
            WHERE MerchantId = @merchantId AND TerminalId = @terminalId
              AND MerchantTransactionId = @transactionId AND OrderReference = @orderReference
              AND IsReversal = 0
            LIMIT 1
            """;
        using var conn = _db.CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<Transaction>(sql, new { merchantId, terminalId, transactionId, orderReference });
    }

    public async Task<string> GenerateUniqueStanAsync()
    {
        // STAN is a 6-digit numeric string (000001–999999), cycles round
        using var conn = _db.CreateConnection();

        for (int attempt = 0; attempt < 10; attempt++)
        {
            var stan = Random.Shared.Next(1, 999999).ToString("D6");
            var exists = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM transactions WHERE IsoStan = @stan AND DATE(CreatedOn) = CURDATE()",
                new { stan });

            if (exists == 0)
                return stan;
        }

        throw new InvalidOperationException("Unable to generate unique STAN after 10 attempts.");
    }
}
