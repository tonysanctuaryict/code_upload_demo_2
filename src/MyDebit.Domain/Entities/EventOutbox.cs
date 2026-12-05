namespace MyDebit.Domain.Entities;

public class EventOutbox
{
    public long Id { get; set; }
    public string EventOutboxUUID { get; set; } = Guid.NewGuid().ToString();
    public long? TransactionId { get; set; }
    public string? AggregateId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty; // JSON
    public string Status { get; set; } = "PENDING";
    public int RetryCount { get; set; } = 0;
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedOn { get; set; }
}
