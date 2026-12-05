using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class IsoMessageRepository : IIsoMessageRepository
{
    private readonly IDbConnectionFactory _db;

    public IsoMessageRepository(IDbConnectionFactory db) => _db = db;

    public async Task<long> InsertAsync(IsoMessage msg)
    {
        const string sql = """
            INSERT INTO isomessages
                (TransactionId, TransactionUUID, IsoMessageUUID, MTI, Direction,
                 Stan, RRN, IsoPayload, ParsedJson, IsTimeout, CreatedOn)
            VALUES
                (@TransactionId, @TransactionUUID, @IsoMessageUUID, @MTI, @Direction,
                 @Stan, @RRN, @IsoPayload, @ParsedJson, @IsTimeout, @CreatedOn);
            SELECT LAST_INSERT_ID();
            """;

        using var conn = _db.CreateConnection();
        return await conn.ExecuteScalarAsync<long>(sql, msg);
    }

    public async Task<IsoMessage?> GetByStanAsync(string stan, string mti)
    {
        const string sql = "SELECT * FROM isomessages WHERE Stan = @stan AND MTI = @mti LIMIT 1";
        using var conn = _db.CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<IsoMessage>(sql, new { stan, mti });
    }
}
