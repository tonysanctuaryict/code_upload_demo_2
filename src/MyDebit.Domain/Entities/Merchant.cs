namespace MyDebit.Domain.Entities;

public class Merchant
{
    public int Id { get; set; }
    public string MerchantCode { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Status { get; set; }
    public string MerchantSecret { get; set; } = string.Empty;
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
    public string? CreatedBy { get; set; }
    public DateTime? UpdatedOn { get; set; }
    public string? UpdatedBy { get; set; }

    /// <summary>Optional callback URL. When set, txn.completed events POST the result here.</summary>
    public string? WebhookUrl { get; set; }

    /// <summary>Maximum delivery attempts for webhook (default 3).</summary>
    public int? WebhookRetryMax { get; set; } = 3;
}
