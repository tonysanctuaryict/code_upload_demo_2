namespace MyDebit.Domain.Entities;

public class MonitorEvent
{
    public long Id { get; set; }
    public string TopicName { get; set; } = string.Empty;   // kafka topic this event came from
    public string EventType { get; set; } = string.Empty;   // best-effort extracted from payload
    public string Stan { get; set; } = string.Empty;        // best-effort extracted from payload
    public string RawPayload { get; set; } = string.Empty;  // full JSON — always stored
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}
