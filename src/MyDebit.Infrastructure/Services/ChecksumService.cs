using System.Security.Cryptography;
using System.Text;
using MyDebit.Application.Services;

namespace MyDebit.Infrastructure.Services;

public class ChecksumService : IChecksumService
{
    public bool Validate(
        string merchantCode,
        string transactionId,
        string amount,
        string currency,
        string orderReference,
        string merchantSecret,
        string providedChecksum)
    {
        var payload = $"{merchantCode}{transactionId}{amount}{currency}{orderReference}{merchantSecret}";
        return ValidateRaw(payload, merchantSecret, providedChecksum);
    }

    public bool ValidateRaw(string payload, string merchantSecret, string providedChecksum)
    {
        if (string.IsNullOrWhiteSpace(providedChecksum))
            return false;

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(merchantSecret));
        var hashBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        var computed  = Convert.ToHexString(hashBytes); // uppercase hex

        var expectedBytes = Encoding.UTF8.GetBytes(computed.ToUpperInvariant());
        var providedBytes = Encoding.UTF8.GetBytes(providedChecksum.ToUpperInvariant());

        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    public string Compute(string payload, string merchantSecret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(merchantSecret));
        var hashBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hashBytes).ToUpperInvariant();
    }
}
