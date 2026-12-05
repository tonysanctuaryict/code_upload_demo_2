namespace MyDebit.ISO8583.Models;

/// <summary>
/// ISO 8583 MTI 0400 — Reversal Request.
/// DE90 carries the original message data (original MTI + original STAN).
/// </summary>
public class Iso0400
{
    public string MTI { get; set; } = "0400";

    /// <summary>Primary Account Number (not stored to DB — in-memory only).</summary>
    public string DE2_PAN { get; set; } = string.Empty;

    public string DE4_Amount { get; set; } = string.Empty;
    public string DE11_Stan { get; set; } = string.Empty;
    public string DE14_Expiry { get; set; } = string.Empty;
    public string DE37_Reference { get; set; } = string.Empty;

    /// <summary>Original approval code from the 0200/0210 transaction being reversed.</summary>
    public string DE38_OriginalApprovalCode { get; set; } = string.Empty;

    public string DE41_TerminalId { get; set; } = string.Empty;
    public string DE42_MerchantCode { get; set; } = string.Empty;
    public string DE49_Currency { get; set; } = string.Empty;

    /// <summary>Original data element — "0200|{OriginalStan}".</summary>
    public string DE90_OriginalData { get; set; } = string.Empty;
}
