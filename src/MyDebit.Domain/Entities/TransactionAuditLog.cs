namespace MyDebit.Domain.Entities;

/// <summary>
/// Maps to the transactionauditlog table.
/// PCI-DSS: the Data field MUST NOT contain raw PAN, CVV, or PIN blocks.
/// The repository layer enforces masking before any INSERT.
/// </summary>
public class TransactionAuditLog
{
    public long Id { get; set; }
    public string Entity { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public long? TransactionId { get; set; }
    public string? TransactionUUID { get; set; }
    public string Action { get; set; } = string.Empty;

    /// <summary>
    /// JSON payload. Any PAN-like digit sequences are masked (XXXXXXXX format)
    /// by the repository before persisting. Never store raw PAN here.
    /// </summary>
    public string Data { get; set; } = "{}";

    // Denormalised from the transactions row so the audit log is self-contained.
    public int? MerchantId { get; set; }
    public string? MerchantTransactionId { get; set; }
    public string? OrderReference { get; set; }

    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
}
