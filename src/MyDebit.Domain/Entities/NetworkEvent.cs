namespace MyDebit.Domain.Entities;

public class NetworkEvent
{
    public long Id { get; set; }
    public string EventType { get; set; } = string.Empty;   // "LogonAcknowledged", "EchoSuccess", "CutoverAcknowledged", etc.
    public string Stan { get; set; } = string.Empty;
    public string? ResponseCode { get; set; }
    public DateTime OccurredUtc { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}
