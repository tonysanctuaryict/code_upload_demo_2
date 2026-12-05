using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace MyDebit.PaynetGateway.Services;

/// <summary>
/// Decrypts AES-256-GCM values produced by MyDebit.Infrastructure.AesFieldEncryptionService.
/// Ciphertext format: Base64(nonce[12] + tag[16] + ciphertext)
/// Key sourced from configuration key "FieldEncryption:Key" (Base64-encoded 32-byte value).
///
/// This is a standalone copy intentionally duplicated here so that MyDebit.PaynetGateway
/// has no dependency on MyDebit.Infrastructure. Consolidate later if needed.
/// </summary>
public sealed class AesFieldDecryptionService : IFieldDecryptionService
{
    private const int NonceSize = 12;
    private const int TagSize   = 16;

    private readonly byte[] _key;

    public AesFieldDecryptionService(IConfiguration configuration)
    {
        var base64Key = configuration["FieldEncryption:Key"]
            ?? throw new InvalidOperationException(
                "FieldEncryption:Key is not configured.");

        _key = Convert.FromBase64String(base64Key);

        if (_key.Length != 32)
            throw new InvalidOperationException(
                $"FieldEncryption:Key must be exactly 32 bytes (256 bits). Got {_key.Length} bytes.");
    }

    public string Decrypt(string encryptedBase64)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encryptedBase64);

        var combined = Convert.FromBase64String(encryptedBase64);

        if (combined.Length < NonceSize + TagSize)
            throw new CryptographicException("Encrypted payload is too short.");

        var nonce      = combined[..NonceSize];
        var tag        = combined[NonceSize..(NonceSize + TagSize)];
        var ciphertext = combined[(NonceSize + TagSize)..];
        var plaintext  = new byte[ciphertext.Length];

        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);

        return Encoding.UTF8.GetString(plaintext);
    }
}
