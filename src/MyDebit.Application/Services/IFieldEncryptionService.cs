namespace MyDebit.Application.Services;

/// <summary>
/// AES-256-GCM authenticated encryption for sensitive card fields
/// stored in the event outbox (Pan, ExpiryYYMM).
/// Ciphertext format: Base64(nonce[12] + tag[16] + ciphertext)
/// </summary>
public interface IFieldEncryptionService
{
    string Encrypt(string plaintext);
    string Decrypt(string ciphertext);
}
