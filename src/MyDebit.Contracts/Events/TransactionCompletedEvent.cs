namespace MyDebit.Contracts.Events;

/// <summary>
/// Published to topic: txn.completed
/// Final result of the payment flow.
/// </summary>
public record TransactionCompletedEvent(
    string TransactionUUID,
    string TransactionNo,
    string Status,          // APPROVED / DECLINED
    string? ResponseCode,
    string? ApprovalCode,
    DateTime CompletedOn
);
