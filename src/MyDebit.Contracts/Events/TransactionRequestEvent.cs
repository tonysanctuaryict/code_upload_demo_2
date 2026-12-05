namespace MyDebit.Contracts.Events;

/// <summary>
/// Published to topic: txn.request
/// Triggers ISO 0200 build in Worker.
/// Pan and ExpiryYYMM are AES-256-GCM encrypted (PCI DSS).
/// Decrypt with IFieldEncryptionService before use.
/// </summary>
public record TransactionRequestEvent(
    string TransactionUUID,
    string TransactionNo,
    string MerchantCode,
    string? TerminalId,
    decimal Amount,
    string Currency,
    string OrderReference,
    // AES-256-GCM encrypted — never stored or logged as plaintext
    string Pan,
    string ExpiryYYMM,
    string ProcessingCode,
    // Optional merchant-supplied fields (Track2Data AES-256-GCM encrypted)
    string? EncryptedTrack2Data    = null,
    string? MerchantNameLocation   = null
);
