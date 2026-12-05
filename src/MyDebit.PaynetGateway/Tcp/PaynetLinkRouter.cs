using Microsoft.Extensions.Logging;
using MyDebit.PaynetIso8583;

namespace MyDebit.PaynetGateway.Tcp;

/// <summary>
/// Fronts both PayNet links. The gateway runs the inbound listener and the outbound dialler at the
/// same time, but Kafka-originated 0200/0400 (and the participant-initiated echo) must go out over
/// exactly one of them — the link named by PaynetGateway:OutboundLink.
///
/// Inbound network management is NOT routed: an unsolicited 0800/0820/0500 is passed up together
/// with the link it arrived on, so the 0810/0830/0510 reply goes back out on that same socket.
/// </summary>
public sealed class PaynetLinkRouter : IPaynetLink, IDisposable
{
    private readonly IPaynetLink? _server;
    private readonly IPaynetLink? _client;
    private readonly IPaynetLink _outbound;
    private readonly ILogger<PaynetLinkRouter> _logger;
    private int _started;

    public PaynetLinkRouter(
        IPaynetLink? server,
        IPaynetLink? client,
        string outboundLinkName,
        ILogger<PaynetLinkRouter> logger)
    {
        _server  = server;
        _client  = client;
        _logger  = logger;

        _outbound = outboundLinkName.Equals("Server", StringComparison.OrdinalIgnoreCase)
            ? server ?? throw new InvalidOperationException(
                "PaynetGateway:OutboundLink is \"Server\" but PaynetGateway:ServerEnabled is false.")
            : outboundLinkName.Equals("Client", StringComparison.OrdinalIgnoreCase)
                ? client ?? throw new InvalidOperationException(
                    "PaynetGateway:OutboundLink is \"Client\" but PaynetGateway:Client:Enabled is false.")
                : throw new InvalidOperationException(
                    $"PaynetGateway:OutboundLink must be \"Client\" or \"Server\", got \"{outboundLinkName}\".");

        // Wired here rather than by the worker so the child links are never left with a null
        // callback: each closure reads this router's property at invoke time, so assignment order
        // by the worker does not matter.
        foreach (var link in Links())
        {
            var captured = link;
            captured.UnsolicitedMessageReceived =
                (msg, _) => UnsolicitedMessageReceived?.Invoke(msg, captured) ?? Task.CompletedTask;
            captured.Connected =
                _ => Connected?.Invoke(captured) ?? Task.FromResult(true);
        }

        _logger.LogInformation("[TCP:Router] Links: Server={Server}, Client={Client}, outbound={Outbound}",
            server is null ? "Disabled" : "Enabled",
            client is null ? "Disabled" : "Enabled",
            _outbound.Name);
    }

    public string Name => "Router";

    public Func<Iso8583Message, IPaynetLink, Task>? UnsolicitedMessageReceived { get; set; }

    public Func<IPaynetLink, Task<bool>>? Connected { get; set; }

    /// <summary>Reflects the outbound link — the one transactions are sent on.</summary>
    public bool IsConnected => _outbound.IsConnected;

    /// <summary>Reflects the outbound link — the one transactions are sent on.</summary>
    public bool IsReady => _outbound.IsReady;

    /// <summary>
    /// Starts every enabled link. Idempotent one-shot, so the reconnect loop calling this on every
    /// tick can never race the client link's dial loop into a second socket.
    /// </summary>
    public async Task ConnectAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;

        foreach (var link in Links())
        {
            _logger.LogInformation("[TCP:Router] Starting link {Link}", link.Name);
            await link.ConnectAsync(ct);
        }
    }

    public Task SendAsync(byte[] messageBytes, CancellationToken ct) =>
        _outbound.SendAsync(messageBytes, ct);

    public Task<byte[]> SendAndWaitAsync(byte[] messageBytes, CancellationToken ct) =>
        _outbound.SendAndWaitAsync(messageBytes, ct);

    public Task<byte[]> SendHandshakeAsync(byte[] messageBytes, CancellationToken ct) =>
        _outbound.SendHandshakeAsync(messageBytes, ct);

    public void DisposeConnection() => _outbound.DisposeConnection();

    private IEnumerable<IPaynetLink> Links()
    {
        if (_server is not null) yield return _server;
        if (_client is not null) yield return _client;
    }

    public void Dispose()
    {
        foreach (var link in Links())
            if (link is IDisposable d)
                try { d.Dispose(); } catch { /* ignore */ }
    }
}
