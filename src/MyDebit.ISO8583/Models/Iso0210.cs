namespace MyDebit.ISO8583.Models;

public class Iso0210
{
    public string MTI { get; set; } = "0210";
    public string DE11_Stan { get; set; } = string.Empty;
    public string DE39_ResponseCode { get; set; } = string.Empty;
    public string? DE38_ApprovalCode { get; set; }
}
