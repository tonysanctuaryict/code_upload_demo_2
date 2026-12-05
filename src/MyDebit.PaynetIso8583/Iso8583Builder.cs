using System.Text;

namespace MyDebit.PaynetIso8583;

/// <summary>
/// Builds a binary ISO 8583 message byte array from an <see cref="Iso8583Message"/>.
///
/// Supports primary bitmap (DEs 2–64) and secondary bitmap (DEs 65–128).
/// When any DE ≥ 65 is present, bit 1 of the primary bitmap is set and the secondary
/// bitmap is written immediately after the primary bitmap.
///
/// Wire layout:
///   [MTI 4 bytes ASCII]
///   [Primary Bitmap 16 bytes ASCII hex]
///   [Secondary Bitmap 16 bytes ASCII hex] — only when DE ≥ 65 is present (bit 1 set)
///   [Data elements in ascending DE order (2–64, then 65–128)]
///
/// The bitmaps carry 64 bits each as 16 hexadecimal characters, not 8 raw bytes: PayNet sends
/// the message "entirely in display format" and lists the bitmaps among the elements that differ
/// from the ISO standard (spec 2.2.4 and 2.3.1). Writing them as binary is silently unparseable
/// at the far end — PayNet simply never answers.
///
/// Encoding rules per field type:
///   Fixed-Numeric    → left-padded with '0' to MaxLength, ASCII bytes
///   Fixed-Alphanum   → right-padded with ' ' to MaxLength, ASCII bytes
///   LLVar            → 2-digit ASCII decimal length + ASCII value (max MaxLength chars)
///   LLLVar           → 3-digit ASCII decimal length + ASCII value (max MaxLength chars)
/// </summary>
public static class Iso8583Builder
{
    public static byte[] Build(Iso8583Message message, IReadOnlyDictionary<int, Iso8583FieldDef> schema)
    {
        var ms = new MemoryStream(256);

        // MTI — 4 ASCII bytes
        ms.Write(Encoding.ASCII.GetBytes(message.Mti.PadLeft(4, '0')));

        // Determine whether secondary bitmap is needed
        bool needsSecondary = message.Fields.Keys.Any(k => k >= 65);

        // Primary bitmap — 64 bits, written as 16 ASCII hex characters
        var bitmap = new byte[8];
        if (needsSecondary)
            bitmap[0] |= 0x80; // bit 1 = secondary bitmap present
        foreach (var de in message.Fields.Keys.Where(k => k >= 2 && k <= 64))
        {
            var bitIndex = de - 1;
            bitmap[bitIndex / 8] |= (byte)(0x80 >> (bitIndex % 8));
        }
        WriteBitmap(ms, bitmap);

        // Secondary bitmap — another 16 ASCII hex characters, immediately after primary
        if (needsSecondary)
        {
            var secondary = new byte[8];
            foreach (var de in message.Fields.Keys.Where(k => k >= 65 && k <= 128))
            {
                var bitIndex = de - 65;
                secondary[bitIndex / 8] |= (byte)(0x80 >> (bitIndex % 8));
            }
            WriteBitmap(ms, secondary);
        }

        // Data elements — all DEs ≥ 2 in ascending order, present in Fields AND in schema
        foreach (var de in message.Fields.Keys.Where(k => k >= 2).OrderBy(k => k))
        {
            if (!schema.TryGetValue(de, out var def)) continue;
            EncodeField(ms, message.Fields[de], def);
        }

        return ms.ToArray();
    }

    /// <summary>Writes 8 bitmap bytes as the 16 uppercase ASCII hex characters PayNet expects.</summary>
    private static void WriteBitmap(MemoryStream ms, byte[] bitmap) =>
        ms.Write(Encoding.ASCII.GetBytes(Convert.ToHexString(bitmap)));

    private static void EncodeField(MemoryStream ms, string value, Iso8583FieldDef def)
    {
        switch (def.Type)
        {
            case FieldType.Fixed:
            {
                string padded = def.Format == FieldFormat.Numeric
                    ? value.PadLeft(def.MaxLength, '0')
                    : value.PadRight(def.MaxLength, ' ');
                var encoded = padded.Length > def.MaxLength ? padded[..def.MaxLength] : padded;
                ms.Write(Encoding.ASCII.GetBytes(encoded));
                break;
            }

            case FieldType.LLVar:
            {
                var data = value.Length > def.MaxLength ? value[..def.MaxLength] : value;
                ms.Write(Encoding.ASCII.GetBytes(data.Length.ToString("D2")));
                ms.Write(Encoding.ASCII.GetBytes(data));
                break;
            }

            case FieldType.LLLVar:
            {
                var data = value.Length > def.MaxLength ? value[..def.MaxLength] : value;
                ms.Write(Encoding.ASCII.GetBytes(data.Length.ToString("D3")));
                ms.Write(Encoding.ASCII.GetBytes(data));
                break;
            }

            default:
                throw new NotSupportedException($"FieldType '{def.Type}' is not supported.");
        }
    }
}
