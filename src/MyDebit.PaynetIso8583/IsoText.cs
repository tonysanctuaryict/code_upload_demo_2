using System.Text;

namespace MyDebit.PaynetIso8583;

/// <summary>Rendering helpers for putting raw ISO 8583 frames into a log.</summary>
public static class IsoText
{
    /// <summary>
    /// ASCII view of a frame with every non-printable byte shown as '.', so a trailing ETX or a
    /// binary MAC cannot inject control characters into the log.
    /// </summary>
    public static string Printable(byte[] frame) =>
        string.Create(frame.Length, frame, (span, src) =>
        {
            for (var i = 0; i < src.Length; i++)
                span[i] = src[i] is >= 0x20 and <= 0x7E ? (char)src[i] : '.';
        });

    /// <summary>
    /// Renders a frame as its PayNet header, MTI, both bitmaps, every data element with its schema
    /// name, then the whole frame in ASCII and hex. Decoding is best-effort: a frame that will not
    /// parse is precisely the one worth dumping, so the raw bodies are emitted either way.
    ///
    /// A frame that still carries its 12-byte PayNet header is recognised by the "ISO" literal —
    /// an ISO body cannot begin that way, its first four bytes are the numeric MTI — and that
    /// header is reported as observed.
    /// </summary>
    /// <param name="frame">Bytes as they are or will be on the wire, with or without the header.</param>
    /// <param name="derivedHeader">
    /// Header to report for a frame that carries none. Pass a value only where it is genuinely
    /// known: on send the link derives the header from the MTI, so those exact characters do reach
    /// the wire. Leave it null for a received frame whose header the read loop already stripped —
    /// deriving one there would print bytes the peer never sent and pass them off as observed.
    /// </param>
    public static string Describe(byte[] frame, string? derivedHeader = null)
    {
        var sb = new StringBuilder();

        var carriesHeader = frame.Length >= PayNetHeader.Length
                            && frame[0] == (byte)'I' && frame[1] == (byte)'S' && frame[2] == (byte)'O';

        var header = carriesHeader
            ? Encoding.ASCII.GetString(frame, 0, PayNetHeader.Length)
            : derivedHeader;

        if (!string.IsNullOrEmpty(header))
            sb.Append("  [HDR  ] - [").Append(header).AppendLine("]");

        var iso = carriesHeader ? PayNetHeader.Length : 0;

        if (frame.Length >= iso + 4)
            sb.Append("  [MTI  ] - [").Append(Encoding.ASCII.GetString(frame, iso, 4)).AppendLine("]");

        // Bitmaps are 16 ASCII hex characters each on the wire, not 8 binary bytes.
        if (frame.Length >= iso + 20)
        {
            var primary = Encoding.ASCII.GetString(frame, iso + 4, 16);
            sb.Append("  [BMP  ] - [").Append(primary).AppendLine("] Primary Bitmap");

            if (IsHex(primary) && (Convert.FromHexString(primary)[0] & 0x80) != 0 && frame.Length >= iso + 36)
                sb.Append("  [0001 ] - [").Append(Encoding.ASCII.GetString(frame, iso + 20, 16))
                  .AppendLine("] Secondary Bitmap");
        }

        try
        {
            var msg = Iso8583Parser.Parse(carriesHeader ? PayNetHeader.StripHeader(frame) : frame,
                PaynetFieldSchema.Fields);

            foreach (var de in msg.Fields.Keys.OrderBy(k => k))
            {
                var name  = PaynetFieldSchema.Fields.TryGetValue(de, out var def) ? def.Name : "(not in schema)";
                var value = msg.Get(de) ?? string.Empty;

                sb.Append("  [").Append(de.ToString("D4")).Append(" ] - [")
                  .Append(IsCardData(de) ? new string('*', value.Trim().Length) : value)
                  .Append("] ").AppendLine(name);
            }
        }
        catch (Exception ex)
        {
            sb.Append("  [FIELDS] - could not parse: ").AppendLine(ex.Message);
        }

        sb.Append("  ASCII - [").Append(Printable(frame)).AppendLine("]");
        sb.Append("  HEX   - [").Append(Convert.ToHexString(frame)).Append(']');
        return sb.ToString();
    }

    /// <summary>
    /// Data elements whose value is card data: DE2 the PAN, DE35 Track 2 which embeds it. They are
    /// masked in the field table, matching PaynetGatewayWorker.LogIsoFields. The ASCII and HEX
    /// lines below are the literal bytes and still carry them — that is what they are for.
    /// </summary>
    private static bool IsCardData(int de) => de is 2 or 35;

    private static bool IsHex(string s) =>
        s.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f');
}
