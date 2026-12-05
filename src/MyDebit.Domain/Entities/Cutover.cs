namespace MyDebit.Domain.Entities;

public class Cutover
{
    public long Id { get; set; }
    public string MessageType { get; set; } = string.Empty;    // "0800", "0820", "0821"
    public string Stan { get; set; } = string.Empty;
    public string SettlementDate { get; set; } = string.Empty; // MMDD
    public string ResponseCode { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}
