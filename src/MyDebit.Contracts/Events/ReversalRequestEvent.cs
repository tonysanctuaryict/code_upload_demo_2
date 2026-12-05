namespace MyDebit.Contracts.Events;

/// <summary>
/// Published to topic: txn.reversal
/// Triggers ISO 0400 build and dispatch to switch.
/// </summary>
public record ReversalRequestEvent(
    string ReversalUUID,
    string ReversalNo,
    string OriginalTransactionUUID,
    string MerchantCode,
    string TerminalId,
    decimal Amount,
    string Currency,
    string? OriginalStan,
    string? OriginalApprovalCode,
    string? IsoExpiry,
    string ProcessingCode  // "200000" = reversal
);
