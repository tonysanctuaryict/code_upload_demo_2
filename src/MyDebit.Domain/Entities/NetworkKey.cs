namespace MyDebit.Domain.Entities;

public class NetworkKey
{
    public long Id { get; set; }
    public string Stan { get; set; } = string.Empty;
    public string KeyUsage { get; set; } = string.Empty;
    public string CheckDigits { get; set; } = string.Empty;
    public string KeyCheckValue { get; set; } = string.Empty;
    public string HsmStatus { get; set; } = "pending";
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}
