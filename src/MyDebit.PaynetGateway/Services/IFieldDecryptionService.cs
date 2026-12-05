namespace MyDebit.PaynetGateway.Services;

/// <summary>
/// Decrypts AES-256-GCM encrypted field values (PAN, Expiry).
/// </summary>
public interface IFieldDecryptionService
{
    string Decrypt(string encryptedBase64);
}
