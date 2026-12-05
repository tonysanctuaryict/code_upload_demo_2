using System.Security.Cryptography;
using System.Text;

namespace MyDebit.PaynetIso8583;

/// <summary>
/// Software MAC computation — ISO 9797 MAC Algorithm 1, Padding Method 1, 3DES-CBC.
/// Used by the dev stub (StubHsmService) and the PayNet host simulator.
/// Production path uses the real HSM (PayshieldHsmService) instead.
/// </summary>
public static class MacComputer
{
    /// <summary>
    /// Builds the MAC data buffer: MTI + all present DEs in ascending order,
    /// excluding DE64 and DE128, wire-encoded (Fixed padded; LLVar/LLLVar with length prefix).
    /// </summary>
    public static string BuildDataBuffer(Iso8583Message message, IReadOnlyDictionary<int, Iso8583FieldDef> schema)
    {
        var sb = new StringBuilder();
        sb.Append(message.Mti);
        foreach (var de in message.Fields.Keys.Where(k => k >= 2 && k != 64 && k != 128).OrderBy(k => k))
        {
            if (!schema.TryGetValue(de, out var def)) continue;
            sb.Append(EncodeField(message.Fields[de], def));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Computes a 16-char uppercase hex MAC using 3DES-CBC (ISO 9797 Alg 1, zero IV, zero padding).
    /// <paramref name="takKey"/> must be 16 bytes (double-length 3DES).
    /// </summary>
    public static string Compute(string macDataBuffer, byte[] takKey)
    {
        var data = Encoding.ASCII.GetBytes(macDataBuffer);

        // ISO 9797 Padding Method 1: pad with 0x00 to the next multiple of 8
        int paddedLen = Math.Max(8, ((data.Length + 7) / 8) * 8);
        var padded = new byte[paddedLen]; // zero-initialised = correct ISO 9797 Method 1 padding
        Buffer.BlockCopy(data, 0, padded, 0, data.Length);

        using var des = TripleDES.Create();
        des.Key     = takKey;
        des.IV      = new byte[8]; // zero IV
        des.Mode    = CipherMode.CBC;
        des.Padding = PaddingMode.None; // manual padding done above

        using var enc = des.CreateEncryptor();
        var result = enc.TransformFinalBlock(padded, 0, paddedLen);

        // MAC = last 8 bytes → 16 uppercase hex chars
        return Convert.ToHexString(result, result.Length - 8, 8);
    }

    /// <summary>Returns true if the computed MAC matches <paramref name="receivedMac"/> (case-insensitive).</summary>
    public static bool Verify(string macDataBuffer, byte[] takKey, string receivedMac) =>
        string.Equals(Compute(macDataBuffer, takKey), receivedMac, StringComparison.OrdinalIgnoreCase);

    private static string EncodeField(string value, Iso8583FieldDef def) => def.Type switch
    {
        FieldType.LLVar                                            => value.Length.ToString("D2") + value,
        FieldType.LLLVar                                           => value.Length.ToString("D3") + value,
        FieldType.Fixed when def.Format == FieldFormat.Numeric     => value.PadLeft(def.MaxLength, '0'),
        _                                                          => value.PadRight(def.MaxLength, ' '),
    };
}
