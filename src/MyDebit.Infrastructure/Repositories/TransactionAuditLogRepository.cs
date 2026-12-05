using System.Text.RegularExpressions;
using Dapper;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using MyDebit.Infrastructure.Data;

namespace MyDebit.Infrastructure.Repositories;

/// <summary>
/// Persists audit events to the transactionauditlog table.
///
/// PCI-DSS enforcement: before any INSERT the Data JSON is passed through
/// <see cref="ScrubPan"/> which finds digit sequences of 13-19 characters
/// (Luhn-range card numbers) and replaces them with a masked form
/// (first 6 + asterisks + last 4).  This is a last-resort safety net —
/// callers must not pass raw PANs in the first place.
/// </summary>
public class TransactionAuditLogRepository : ITransactionAuditLogRepository
{
    // Matches standalone digit runs 13-19 chars (ISO 7812 PAN length range).
    // Word-boundary anchors prevent matching partial numbers inside longer
    // numeric strings (e.g. amounts, STANs are ≤ 12 digits).
    private static readonly Regex PanPattern =
        new(@"(?<!\d)(\d{13,19})(?!\d)", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private readonly IDbConnectionFactory _db;

    public TransactionAuditLogRepository(IDbConnectionFactory db) => _db = db;

    public async Task<long> InsertAsync(TransactionAuditLog entry)
    {
        // PCI-DSS: mask any PAN-like digit sequences that may have leaked into Data.
        entry.Data = ScrubPan(entry.Data);

        const string sql = """
            INSERT INTO transactionauditlog
                (Entity, EntityId, TransactionId, TransactionUUID, Action, Data,
                 MerchantId, MerchantTransactionId, OrderReference, CreatedOn)
            VALUES
                (@Entity, @EntityId, @TransactionId, @TransactionUUID, @Action, @Data,
                 @MerchantId, @MerchantTransactionId, @OrderReference, @CreatedOn);
            SELECT LAST_INSERT_ID();
            """;

        using var conn = _db.CreateConnection();
        return await conn.ExecuteScalarAsync<long>(sql, entry);
    }

    /// <summary>
    /// Masks every PAN-like digit run in <paramref name="json"/>.
    /// Example: "4111111111111111" → "411111******1111"
    /// </summary>
    internal static string ScrubPan(string json)
    {
        if (string.IsNullOrEmpty(json)) return json;

        return PanPattern.Replace(json, m =>
        {
            var pan = m.Value;
            if (pan.Length < 10) return pan; // too short to mask safely — leave as-is
            return $"{pan[..6]}{new string('*', pan.Length - 10)}{pan[^4..]}";
        });
    }
}
