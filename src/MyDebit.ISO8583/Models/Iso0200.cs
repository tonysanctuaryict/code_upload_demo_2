namespace MyDebit.ISO8583.Models;

public class Iso0200
{
    public string MTI { get; set; } = "0200";
    public string DE2_PAN { get; set; } = string.Empty;
    public string DE4_Amount { get; set; } = string.Empty;
    public string DE11_Stan { get; set; } = string.Empty;
    public string DE14_Expiry { get; set; } = string.Empty;  // YYMM
    public string DE37_Reference { get; set; } = string.Empty;
    public string DE41_TerminalId { get; set; } = string.Empty;
    public string DE42_MerchantCode { get; set; } = string.Empty;
    public string DE49_Currency { get; set; } = string.Empty;
}
