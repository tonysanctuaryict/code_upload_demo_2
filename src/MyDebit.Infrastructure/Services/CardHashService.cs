using System.Security.Cryptography;
using System.Text;
using MyDebit.Application.Services;

namespace MyDebit.Infrastructure.Services;

public class CardHashService : ICardHashService
{
    public string HashPan(string pan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pan);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(pan.Trim()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public string MaskPan(string pan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pan);
        pan = pan.Trim();
        if (pan.Length < 10)
            throw new ArgumentException("PAN too short to mask.", nameof(pan));

        var visible = pan[..6];
        var last4 = pan[^4..];
        var masked = new string('*', pan.Length - 10);
        return $"{visible}{masked}{last4}";
    }

    public string GetBin(string pan) =>
        string.IsNullOrWhiteSpace(pan) || pan.Length < 6
            ? throw new ArgumentException("PAN too short.", nameof(pan))
            : pan.Trim()[..6];

    public string GetLast4(string pan) =>
        string.IsNullOrWhiteSpace(pan) || pan.Length < 4
            ? throw new ArgumentException("PAN too short.", nameof(pan))
            : pan.Trim()[^4..];

    /// <summary>Converts month (MM) and year (YY or YYYY) to YYMM for ISO DE14.</summary>
    public string ToIsoExpiry(string month, string year)
    {
        var yy = year.Length == 4 ? year[2..] : year;
        return $"{yy}{month.PadLeft(2, '0')}";
    }
}
