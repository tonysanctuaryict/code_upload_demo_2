namespace MyDebit.Contracts.Events;

/// <summary>
/// Published to topic: iso.response
/// Simulator produces this after receiving iso.request.
/// </summary>
public record IsoResponseEvent(
    string TransactionUUID,
    string Stan,
    string IsoPayload   // e.g. "0210|STAN|00"
);
