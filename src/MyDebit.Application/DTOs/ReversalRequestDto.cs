namespace MyDebit.Application.DTOs;

/// <summary>
/// Request DTO for initiating a transaction reversal.
/// Checksum payload: merchantCode + transactionId + originalTransactionUUID
/// </summary>
public class ReversalRequestDto
{
    public string ApiOperation { get; set; } = "REVERSAL";

    /// <summary>MerchantCode as issued by MyDebit.</summary>
    public string MerchantCode { get; set; } = string.Empty;

    /// <summary>Unique ID for this reversal request (used as idempotency key).</summary>
    public string TransactionId { get; set; } = string.Empty;

    /// <summary>UUID of the original APPROVED transaction to reverse.</summary>
    public string OriginalTransactionUUID { get; set; } = string.Empty;

    /// <summary>Terminal ID that initiated the reversal.</summary>
    public string TerminalId { get; set; } = string.Empty;

    /// <summary>
    /// HMAC-SHA256 signature.
    /// Payload: merchantCode + transactionId + originalTransactionUUID
    /// </summary>
    public string Checksum { get; set; } = string.Empty;
}
