using MyDebit.PaynetIso8583;

namespace MyDebit.PaynetGateway.Tcp;

/// <summary>
/// One PayNet TCP link. Implemented by <see cref="PaynetLink"/> (a single inbound listener or
/// outbound dialler) and by <see cref="PaynetLinkRouter"/> (which fronts both and forwards
/// outbound traffic to the configured one).
/// </summary>
public interface IPaynetLink
{
    /// <summary>"Server" (PayNet dials in) or "Client" (the gateway dials PayNet). Used in every log line.</summary>
    string Name { get; }

    /// <summary>True when a peer socket is established. Says nothing about logon.</summary>
    bool IsConnected { get; }

    /// <summary>
    /// True when the link is safe to send transactions on: connected AND either no logon is
    /// required or the logon for this TCP session has been acknowledged.
    /// </summary>
    bool IsReady { get; }

    /// <summary>
    /// Raised for every unsolicited PayNet-initiated frame (0800, 0820, 0821, 0500). The second
    /// argument is the link the frame arrived on — replies must go back out on that same link.
    /// The handler must not block the read loop indefinitely.
    /// </summary>
    Func<Iso8583Message, IPaynetLink, Task>? UnsolicitedMessageReceived { get; set; }

    /// <summary>
    /// Raised once per successfully established connection when the link requires a logon.
    /// Return true when the peer acknowledged the sign-on; false tears the connection down and
    /// (for the client link) triggers a redial.
    /// </summary>
    Func<IPaynetLink, Task<bool>>? Connected { get; set; }

    /// <summary>Starts the link (bind + accept, or dial loop). Idempotent; does not wait for a peer.</summary>
    Task ConnectAsync(CancellationToken ct);

    /// <summary>Sends without waiting for a response — used for 0810/0830/0510 replies.</summary>
    Task SendAsync(byte[] messageBytes, CancellationToken ct);

    /// <summary>
    /// Sends and waits for the response. Waits for the link to become ready (logon complete)
    /// before taking the response slot, so a transaction can never overtake an in-flight logon.
    /// </summary>
    Task<byte[]> SendAndWaitAsync(byte[] messageBytes, CancellationToken ct);

    /// <summary>
    /// Sends and waits for the response WITHOUT the readiness gate. Only for the sign-on itself —
    /// using <see cref="SendAndWaitAsync"/> there would deadlock on its own completion.
    /// </summary>
    Task<byte[]> SendHandshakeAsync(byte[] messageBytes, CancellationToken ct);

    /// <summary>Tears down the current peer connection (not the listener / dial loop).</summary>
    void DisposeConnection();
}
