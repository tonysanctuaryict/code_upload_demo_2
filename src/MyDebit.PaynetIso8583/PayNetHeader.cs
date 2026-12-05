using System.Text;

namespace MyDebit.PaynetIso8583;

/// <summary>
/// PayNet proprietary 12-byte ASCII header that precedes every ISO 8583 message on the wire.
/// Wire layout: "ISO" (3) + ProductIndicator (2) + ReleaseNo (2) + Status (3) + Originator (1) + Responder (1) = 12 bytes.
/// </summary>
public class PayNetHeader
{
    /// <summary>2-char product indicator. "02" = MyDebit.</summary>
    public string ProductIndicator { get; set; } = "02";

    /// <summary>2-char release/version number.</summary>
    public string ReleaseNo { get; set; } = "50";

    /// <summary>3-char message status. "000" = normal.</summary>
    public string Status { get; set; } = "000";

    /// <summary>1-char originator institution identifier.</summary>
    public string Originator { get; set; } = "7";

    /// <summary>1-char responder institution identifier.</summary>
    public string Responder { get; set; } = "7";

    /// <summary>Fixed byte length of every serialised PayNet header.</summary>
    public const int Length = 12; // "ISO" (3) + 2 + 2 + 3 + 1 + 1

    /// <summary>
    /// MTIs PayNet classes as network management or reconciliation (spec 2.2.2). These take
    /// product indicator "00"; financial and reversal traffic takes "02".
    /// </summary>
    private static readonly HashSet<string> NetworkManagementMtis =
        new() { "0800", "0810", "0820", "0821", "0830", "0500", "0510" };

    /// <summary>
    /// Builds the header for a message we are about to send, deriving the two fields the spec ties
    /// to the message itself rather than to the sender:
    /// <list type="bullet">
    ///   <item>Product indicator — "00" for network management, "02" for financial (spec 2.2.2).
    ///   Sending "02" on an 0800 is what a fixed header gets wrong.</item>
    ///   <item>Responder — "to be filled by the recipient", so it stays "0" (undetermined) on a
    ///   request we originate and becomes "7" on a response we create. PayNet does exactly this:
    ///   its own 0800 arrives as ISO005000060, responder "0".</item>
    /// </list>
    /// Originator stays "7": the spec fixes it at "7" (Interchange) for the Acquirer.
    /// </summary>
    public static PayNetHeader ForMti(string mti) => new()
    {
        ProductIndicator = NetworkManagementMtis.Contains(mti) ? "00" : "02",
        Responder        = IsResponse(mti) ? "7" : "0"
    };

    /// <summary>Builds the outbound header for an ISO message, reading its MTI from the first 4 bytes.</summary>
    public static PayNetHeader ForMessage(byte[] isoBytes) =>
        ForMti(isoBytes.Length >= 4 ? Encoding.ASCII.GetString(isoBytes, 0, 4) : string.Empty);

    /// <summary>Digit 3 of the MTI is the message function: 1 = response, 3 = advice response.</summary>
    private static bool IsResponse(string mti) => mti.Length == 4 && mti[2] is '1' or '3';

    /// <summary>Serialises the header to its 12-byte ASCII wire representation.</summary>
    public byte[] ToBytes() => Encoding.ASCII.GetBytes(ToString());

    /// <summary>Returns the 12-character ASCII string form of this header.</summary>
    public override string ToString() =>
        $"ISO{ProductIndicator}{ReleaseNo}{Status}{Originator}{Responder}";

    /// <summary>
    /// Parses a PayNet header from the first <see cref="Length"/> bytes of <paramref name="data"/>.
    /// </summary>
    public static PayNetHeader Parse(byte[] data)
    {
        if (data.Length < Length)
            throw new ArgumentException($"Data too short to contain a PayNet header (need {Length}, got {data.Length}).");

        var s = Encoding.ASCII.GetString(data, 0, Length);
        if (!s.StartsWith("ISO"))
            throw new FormatException($"PayNet header must start with 'ISO', got '{s[..3]}'.");

        return new PayNetHeader
        {
            ProductIndicator = s[3..5],
            ReleaseNo        = s[5..7],
            Status           = s[7..10],
            Originator       = s[10..11],
            Responder        = s[11..12]
        };
    }

    /// <summary>
    /// Strips the PayNet header from <paramref name="frame"/> and returns the remaining ISO 8583 bytes.
    /// </summary>
    public static byte[] StripHeader(byte[] frame)
    {
        if (frame.Length < Length)
            throw new ArgumentException($"Frame too short to contain a PayNet header.");
        var body = new byte[frame.Length - Length];
        Buffer.BlockCopy(frame, Length, body, 0, body.Length);
        return body;
    }

    /// <summary>
    /// Prepends this header's bytes to <paramref name="isoBytes"/> and returns the combined array.
    /// </summary>
    public byte[] Prepend(byte[] isoBytes)
    {
        var headerBytes = ToBytes();
        var result = new byte[Length + isoBytes.Length];
        Buffer.BlockCopy(headerBytes, 0, result, 0, Length);
        Buffer.BlockCopy(isoBytes, 0, result, Length, isoBytes.Length);
        return result;
    }
}
