using System.Text;

namespace MyDebit.PaynetIso8583;

/// <summary>
/// Parses a binary ISO 8583 byte array into an <see cref="Iso8583Message"/>.
///
/// Supports primary bitmap (DEs 2–64) and secondary bitmap (DEs 65–128).
/// The secondary bitmap is present when bit 1 of the primary bitmap is set.
///
/// Wire layout expected:
///   [MTI 4 bytes ASCII]
///   [Primary Bitmap 16 bytes ASCII hex]
///   [Secondary Bitmap 16 bytes ASCII hex] — present only when primary bit 1 is set
///   [Data elements in ascending DE order]
///   [ETX 0x03] — optional; PayNet appends it to every message it initiates
/// </summary>
public static class Iso8583Parser
{
    /// <summary>One bitmap on the wire: 64 bits carried as 16 ASCII hex characters (spec 2.2.4).</summary>
    private const int BitmapLength = 16;

    /// <summary>End of Text. PayNet terminates the messages it initiates with it (spec 2.2.6).</summary>
    private const byte Etx = 0x03;

    public static Iso8583Message Parse(byte[] data, IReadOnlyDictionary<int, Iso8583FieldDef> schema)
    {
        // PayNet appends ETX to every network-management and financial message it initiates. It marks
        // the end of the message rather than belonging to the last field, so drop it before parsing.
        if (data.Length > 0 && data[^1] == Etx)
            data = data[..^1];

        if (data.Length < 4 + BitmapLength) // 4 MTI + 16 bitmap minimum
            throw new FormatException($"ISO 8583 message too short: {data.Length} bytes.");

        int pos = 0;
        var msg = new Iso8583Message();

        // MTI — 4 ASCII bytes
        msg.Mti = Encoding.ASCII.GetString(data, pos, 4);
        pos += 4;

        var bitmap = ReadBitmap(data, ref pos);

        // Secondary bitmap present when bit 1 (MSB of byte 0) is set in primary bitmap
        bool hasSecondary = (bitmap[0] & 0x80) != 0;
        byte[] secondary = Array.Empty<byte>();
        if (hasSecondary)
        {
            if (data.Length < pos + BitmapLength)
                throw new FormatException("Secondary bitmap indicated but message too short.");
            secondary = ReadBitmap(data, ref pos);
        }

        // Decode primary bitmap DEs 2–64 (skip bit 0 = DE 1 = secondary bitmap flag)
        for (int bitIndex = 1; bitIndex < 64; bitIndex++)
        {
            var de = bitIndex + 1;
            bool isSet = (bitmap[bitIndex / 8] & (0x80 >> (bitIndex % 8))) != 0;
            if (!isSet) continue;
            if (!schema.TryGetValue(de, out var def)) throw UnknownField(de);
            if (pos >= data.Length) break;

            var (value, consumed) = DecodeField(data, pos, def);
            msg.Fields[de] = value;
            pos += consumed;
        }

        // Decode secondary bitmap DEs 65–128
        if (hasSecondary)
        {
            for (int bitIndex = 0; bitIndex < 64; bitIndex++)
            {
                var de = bitIndex + 65;
                bool isSet = (secondary[bitIndex / 8] & (0x80 >> (bitIndex % 8))) != 0;
                if (!isSet) continue;
                if (!schema.TryGetValue(de, out var def)) throw UnknownField(de);
                if (pos >= data.Length) break;

                var (value, consumed) = DecodeField(data, pos, def);
                msg.Fields[de] = value;
                pos += consumed;
            }
        }

        return msg;
    }

    /// <summary>Reads one 16-character ASCII hex bitmap and returns the 8 bytes it encodes.</summary>
    private static byte[] ReadBitmap(byte[] data, ref int pos)
    {
        var hex = Encoding.ASCII.GetString(data, pos, BitmapLength);
        pos += BitmapLength;
        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            throw new FormatException($"Bitmap is not 16 ASCII hex characters: '{hex}'.");
        }
    }

    /// <summary>
    /// A DE flagged in the bitmap but absent from the schema cannot be skipped: its length is
    /// unknown, so every following field would be read from the wrong offset and the message would
    /// parse into plausible but wrong values. Fail loudly instead.
    /// </summary>
    private static FormatException UnknownField(int de) => new(
        $"DE {de} is present in the bitmap but not defined in the schema — cannot determine its " +
        "length, so the rest of the message cannot be parsed.");

    private static (string value, int consumed) DecodeField(byte[] data, int pos, Iso8583FieldDef def)
    {
        switch (def.Type)
        {
            case FieldType.Fixed:
            {
                var raw = Encoding.ASCII.GetString(data, pos, def.MaxLength);
                var value = def.Format == FieldFormat.Alphanumeric ? raw.TrimEnd() : raw;
                return (value, def.MaxLength);
            }

            case FieldType.LLVar:
            {
                var len = int.Parse(Encoding.ASCII.GetString(data, pos, 2));
                var value = Encoding.ASCII.GetString(data, pos + 2, len);
                return (value, 2 + len);
            }

            case FieldType.LLLVar:
            {
                var len = int.Parse(Encoding.ASCII.GetString(data, pos, 3));
                var value = Encoding.ASCII.GetString(data, pos + 3, len);
                return (value, 3 + len);
            }

            default:
                throw new NotSupportedException($"FieldType '{def.Type}' is not supported.");
        }
    }
}
