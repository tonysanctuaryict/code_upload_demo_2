namespace MyDebit.Contracts.Events;

/// <summary>
/// Published to Kafka topic: paynet.iso.request
/// Consumed exclusively by MyDebit.PaynetGateway to build a real binary ISO 8583 0200
/// and send it to the PayNet host over TCP/IP.
///
/// Unlike IsoRequestEvent (which has PAN scrubbed), this event carries the AES-256-GCM
/// encrypted PAN and Expiry so the gateway can decrypt and include them in the wire message.
/// These are the same encrypted values stored in the transaction outbox — never re-encrypted.
/// </summary>
public record PaynetIsoRequestEvent(
    string TransactionUUID,
    string Stan,
    string IsoPayload,       // Pipe-delimited, PAN/Expiry replaced with "****" (for non-PAN fields only)
    string EncryptedPan,     // AES-256-GCM encrypted PAN from the txn.request outbox event
    string EncryptedExpiry   // AES-256-GCM encrypted Expiry YYMM from the txn.request outbox event
);
