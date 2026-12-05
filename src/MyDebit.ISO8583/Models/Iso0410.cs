namespace MyDebit.ISO8583.Models;

/// <summary>
/// ISO 8583 MTI 0410 — Reversal Response.
/// </summary>
public class Iso0410
{
    public string MTI { get; set; } = "0410";
    public string DE11_Stan { get; set; } = string.Empty;
    public string DE39_ResponseCode { get; set; } = string.Empty;
    public string? DE38_ApprovalCode { get; set; }
}
