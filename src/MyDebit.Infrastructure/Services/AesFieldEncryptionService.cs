using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using MyDebit.Application.Services;

namespace MyDebit.Infrastructure.Services;

/// <summary>
/// AES-256-GCM authenticated encryption for sensitive card fields in the event outbox.
/// Key is sourced from configuration key "FieldEncryption:Key" as a Base64-encoded 32-byte value.
/// Ciphertext format: Base64(nonce[12] + tag[16] + ciphertext)
/// </summary>
public sealed class AesFieldEncryptionService : IFieldEncryptionService
{
    private const int NonceSize = 12;  // 96-bit nonce recommended for GCM
    private const int TagSize   = 16;  // 128-bit authentication tag

    private readonly byte[] _key;

    public AesFieldEncryptionService(IConfiguration configuration)
    {
        var base64Key = configuration["FieldEncryption:Key"]
            ?? throw new InvalidOperationException(
                "FieldEncryption:Key is not configured. Provide a Base64-encoded 32-byte AES-256 key.");

        _key = Convert.FromBase64String(base64Key);

        if (_key.Length != 32)
            throw new InvalidOperationException(
                $"FieldEncryption:Key must be exactly 32 bytes (256 bits). Got {_key.Length} bytes.");
    }

    public string Encrypt(string plaintext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintext);

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce          = RandomNumberGenerator.GetBytes(NonceSize);
        var tag            = new byte[TagSize];
        var ciphertext     = new byte[plaintextBytes.Length];

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        // Layout: nonce | tag | ciphertext
        var combined = new byte[NonceSize + TagSize + ciphertext.Length];
        Buffer.BlockCopy(nonce,      0, combined, 0,                         NonceSize);
        Buffer.BlockCopy(tag,        0, combined, NonceSize,                 TagSize);
        Buffer.BlockCopy(ciphertext, 0, combined, NonceSize + TagSize,       ciphertext.Length);

        return Convert.ToBase64String(combined);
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
