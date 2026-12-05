namespace MyDebit.Domain.Entities;

public class IsoMessage
{
    public long Id { get; set; }
    public long? TransactionId { get; set; }
    public string TransactionUUID { get; set; } = string.Empty;
    public string IsoMessageUUID { get; set; } = Guid.NewGuid().ToString();
    public string MTI { get; set; } = string.Empty;
    public string Direction { get; set; } = string.Empty;
    public string? Stan { get; set; }
    public string? RRN { get; set; }
    public string? IsoPayload { get; set; }
    public string? ParsedJson { get; set; }
    public bool IsTimeout { get; set; } = false;
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
}
