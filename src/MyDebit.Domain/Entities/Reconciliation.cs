namespace MyDebit.Domain.Entities;

public class Reconciliation
{
    public long Id { get; set; }
    public string Stan { get; set; } = string.Empty;
    public string SettlementDate { get; set; } = string.Empty; // MMDD
    public string ResponseCode { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}
