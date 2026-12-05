using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

public class NetworkKeyRepository : INetworkKeyRepository
{
    private readonly IDbConnectionFactory _db;

    public NetworkKeyRepository(IDbConnectionFactory db) => _db = db;

    public async Task InsertAsync(NetworkKey key, CancellationToken ct = default)
    {
        const string sql = """
            INSERT INTO networkkeys (Stan, KeyUsage, CheckDigits, KeyCheckValue, HsmStatus, ReceivedAt)
            VALUES (@Stan, @KeyUsage, @CheckDigits, @KeyCheckValue, @HsmStatus, CURRENT_TIMESTAMP())
            """;

        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(sql, key);
    }
}
