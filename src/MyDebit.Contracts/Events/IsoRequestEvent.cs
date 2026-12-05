namespace MyDebit.Contracts.Events;

/// <summary>
/// Published to topic: iso.request
/// Consumed by Simulator and PaynetGateway.
/// EncryptedPan/EncryptedExpiry are AES-256-GCM values (null for reversals).
/// </summary>
public record IsoRequestEvent(
    string TransactionUUID,
    string Stan,
    string IsoPayload,          // e.g. "0200|STAN|AMOUNT|..."
    string? EncryptedPan        = null,
    string? EncryptedExpiry     = null,
    string? EncryptedTrack2Data = null,    // AES-256-GCM encrypted Track 2 (if supplied by merchant)
    string? MerchantNameLocation = null    // DE43 override from merchant request
);
