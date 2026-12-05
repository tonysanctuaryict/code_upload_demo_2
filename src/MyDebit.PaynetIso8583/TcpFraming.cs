namespace MyDebit.PaynetIso8583;

/// <summary>
/// TCP framing utilities using a 2-byte big-endian length prefix.
/// Wire format: [length_high][length_low][iso_message_bytes...]
/// </summary>
public static class TcpFraming
{
    /// <summary>Prepend a 2-byte big-endian length header to the message bytes.</summary>
    public static byte[] Frame(byte[] message)
    {
        var framed = new byte[2 + message.Length];
        framed[0] = (byte)(message.Length >> 8);
        framed[1] = (byte)(message.Length & 0xFF);
        Buffer.BlockCopy(message, 0, framed, 2, message.Length);
        return framed;
    }

    /// <summary>
    /// Writes a framed message (length prefix + body) to <paramref name="stream"/>.
    /// </summary>
    public static async Task WriteFrameAsync(Stream stream, byte[] message, CancellationToken ct)
    {
        var framed = Frame(message);
        await stream.WriteAsync(framed, ct);
    }

    /// <summary>
    /// Reads one length-framed message from <paramref name="stream"/>.
    /// Returns null if the connection was closed cleanly before any bytes were read.
    /// </summary>
    public static async Task<byte[]?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var lenBuf = new byte[2];
        var read = await ReadExactAsync(stream, lenBuf, ct);
        // A partial prefix is not a frame: reading on would treat the missing byte as 0x00 and
        // invent a length. Both that and a zero-byte read mean the peer is gone.
        if (read < lenBuf.Length) return null;

        var msgLen = (lenBuf[0] << 8) | lenBuf[1];
        if (msgLen == 0) return Array.Empty<byte>();

        var msgBuf = new byte[msgLen];
        var bodyRead = await ReadExactAsync(stream, msgBuf, ct);
        // Without this the caller receives a buffer zero-padded from the truncation point and parses
        // it as a real message — how a 7-byte TLS alert once surfaced as a 5367-byte "ISO message".
        if (bodyRead < msgLen) return null;
        return msgBuf;
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0) return offset; // connection closed
            offset += read;
        }
        return offset;
    }
}
