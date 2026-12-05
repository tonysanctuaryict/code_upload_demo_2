namespace MyDebit.Domain.Entities;

public class Transaction
{
    public long Id { get; set; }
    public string TransactionUUID { get; set; } = Guid.NewGuid().ToString();
    public string TransactionNo { get; set; } = string.Empty;
    public int? MerchantId { get; set; }
    public string? TerminalId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "MYR";
    public string? IsoStan { get; set; }
    public string? IsoRRN { get; set; }
    public string? IsoMTI { get; set; }
    public string? ProcessingCode { get; set; }
    public string Status { get; set; } = "INIT";
    public string? ResponseCode { get; set; }
    public string? ApprovalCode { get; set; }
    public string? IsoPAN { get; set; }
    public string? Bin { get; set; }
    public string? MerchantTransactionId { get; set; }
    public string? OrderReference { get; set; }
    public bool IsReversal { get; set; } = false;
    public string? ParentTxnUUID { get; set; }
    public int RetryCount { get; set; } = 0;
    public string? LastEvent { get; set; }
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOn { get; set; }
}
