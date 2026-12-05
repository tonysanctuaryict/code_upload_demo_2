namespace MyDebit.Domain.Entities;

public class IdempotencyKey
{
    public long Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public string? MerchantId { get; set; }
    public string? RequestHash { get; set; }
    public long? TransactionId { get; set; }
    public string? TransactionUUID { get; set; }
    public string? Response { get; set; } // JSON
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
}
