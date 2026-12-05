namespace MyDebit.Application.Services;

public interface IChecksumService
{
    /// <summary>
    /// Validates HMAC-SHA256 checksum.
    /// Payload: merchantCode + transactionId + amount + currency + orderReference + merchantSecret
    /// </summary>
    bool Validate(
        string merchantCode,
        string transactionId,
        string amount,
        string currency,
        string orderReference,
        string merchantSecret,
        string providedChecksum);

    /// <summary>
    /// Validates HMAC-SHA256 over a pre-built payload string.
    /// Use for flows with non-standard payload ordering (e.g. reversals).
    /// </summary>
    bool ValidateRaw(string payload, string merchantSecret, string providedChecksum);

    /// <summary>
    /// Computes an HMAC-SHA256 signature over a pre-built payload string.
    /// Use this to sign outbound data (e.g. webhook callbacks).
    /// </summary>
    string Compute(string payload, string merchantSecret);
}
