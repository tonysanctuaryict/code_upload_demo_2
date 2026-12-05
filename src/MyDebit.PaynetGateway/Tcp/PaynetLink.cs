using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MyDebit.PaynetIso8583;

namespace MyDebit.PaynetGateway.Tcp;

/// <summary>
/// One PayNet TCP link, in either direction:
///   - Server mode: binds Host:Port and accepts an inbound connection from PayNet.
///   - Client mode: dials Host:Port and redials whenever the connection drops.
///
/// Everything below connection establishment is shared by both modes: a single active peer,
/// a per-connection read loop, a generation counter that stops a stale connection's teardown
/// from killing a newer one, and one in-flight request/response slot.
///
/// Connection lifecycle:
///   - Lazy: started on the first call to ConnectAsync (idempotent).
///   - Persistent: the listener / dial loop outlives any individual connection.
///   - Single active peer: a newer connection replaces an older one.
///
/// The read loop dispatches incoming frames:
///   - Responses to our requests (0210, 0810, 0830 etc.) -> Channel&lt;byte[]&gt;
///   - Unsolicited PayNet-initiated messages (0800, 0820, 0821, 0500) -> UnsolicitedMessageReceived
///
/// Thread safety:
///   _responseLock: only one send-and-wait in flight at a time.
///   _writeLock:    protects stream writes, so unsolicited replies (0810/0830) can be sent
///                  from the read loop without deadlocking against a send-and-wait.
///   _adoptLock:    makes "evict the current peer, install mine" atomic, which matters now that
///                  a TLS handshake runs off the accept loop and can finish out of order.
/// </summary>
public sealed class PaynetLink : IPaynetLink, IDisposable
{
    private readonly PaynetLinkSettings _settings;
    private readonly ILogger<PaynetLink> _logger;

    private TcpListener? _listener;
    private CancellationTokenSource? _linkCts;
    private Task? _acceptLoopTask;
    private Task? _dialLoopTask;
    private int _started;

    private TcpClient? _client;
    private Stream? _stream;
    private string _remote = "(none)";
    private CancellationTokenSource? _connectionCts;
    private Task? _readLoopTask;
    private long _generation;

    // Accept/dial order vs. adopt order — a slow TLS handshake must not install an older peer
    // over a newer one.
    private readonly SemaphoreSlim _adoptLock = new(1, 1);
    private long _acceptSeq;
    private long _adoptedSeq;

    private volatile bool _logonComplete;
    private TaskCompletionSource<bool> _logonTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private X509Certificate2? _tlsCert;
    private readonly X509Certificate2Collection _extraCerts = new();

    private Channel<byte[]> _responseChannel = Channel.CreateBounded<byte[]>(1);
    private TaskCompletionSource<bool> _connectedTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Reserves the response slot — only one send-and-wait allowed at a time.
    private readonly SemaphoreSlim _responseLock = new(1, 1);
    // Protects TCP stream writes — needed so SendAsync (unsolicited replies) can
    // write without racing against SendHandshakeAsync's write.
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public PaynetLink(PaynetLinkSettings settings, ILogger<PaynetLink> logger)
    {
        _settings = settings;
        _logger   = logger;
    }

    public string Name => _settings.Name;

    /// <summary>
    /// Called by the read loop for every unsolicited PayNet-initiated frame (0800, 0820, 0821, 0500),
    /// passing this link as the source so the reply goes back out on the same socket.
    /// The handler must not block the read loop indefinitely.
    /// </summary>
    public Func<Iso8583Message, IPaynetLink, Task>? UnsolicitedMessageReceived { get; set; }

    /// <summary>Sign-on hook, invoked once per established connection when this link requires a logon.</summary>
    public Func<IPaynetLink, Task<bool>>? Connected { get; set; }

    public bool IsConnected => _client is { Connected: true } && _stream is not null;

    public bool IsReady => IsConnected && (!_settings.RequiresLogon || _logonComplete);

    /// <summary>Starts the link (listener or dial loop). Idempotent. Does not block waiting for a peer.</summary>
    public Task ConnectAsync(CancellationToken ct)
    {
        EnsureStarted();
        return Task.CompletedTask;
    }

    // --- Startup -------------------------------------------------------------------------

    private void EnsureStarted()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;

        _linkCts = new CancellationTokenSource();
        LoadTlsMaterial();

        if (_settings.IsServer) StartListener();
        else                    StartDialLoop();
    }

    private void StartListener()
    {
        var bindAddress = IPAddress.TryParse(_settings.Host, out var addr) ? addr : IPAddress.Any;
        _listener = new TcpListener(bindAddress, _settings.Port);
        _listener.Start();

        _logger.LogInformation("[TCP:{Link}] Listening on {Bind}:{Port} (TLS={TlsEnabled})",
            Name, bindAddress, _settings.Port, _settings.Tls.Enabled);

        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_linkCts!.Token), CancellationToken.None);
    }

    private void StartDialLoop()
    {
        _logger.LogInformation(
            "[TCP:{Link}] Starting dial loop -> {Host}:{Port} (TLS={TlsEnabled}, logon={Logon}, retry {Secs}s)",
            Name, _settings.Host, _settings.Port, _settings.Tls.Enabled,
            _settings.RequiresLogon, _settings.ReconnectIntervalSeconds);

        _dialLoopTask = Task.Run(() => DialLoopAsync(_linkCts!.Token), CancellationToken.None);
    }

    // --- Server mode ---------------------------------------------------------------------

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient newClient;
            try
            {
                newClient = await _listener!.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[TCP:{Link}] Accept failed on {Bind}:{Port}",
                    Name, _settings.Host, _settings.Port);
                continue;
            }

            var seq    = Interlocked.Increment(ref _acceptSeq);
            var remote = SafeRemote(newClient);
            _logger.LogInformation("[TCP:{Link}] TCP accepted from {Remote} (seq {Seq})", Name, remote, seq);

            // The TLS handshake must not run on the accept loop — a peer that opens a socket and
            // never completes the handshake would otherwise stall every subsequent connection.
            _ = Task.Run(() => HandshakeAndAdoptAsync(seq, newClient, remote, ct), CancellationToken.None);
        }
    }

    private async Task HandshakeAndAdoptAsync(long seq, TcpClient tcp, string remote, CancellationToken ct)
    {
        try
        {
            Stream stream;
            if (_settings.Tls.Enabled)
            {
                // A failed handshake must not touch _generation — the currently adopted peer,
                // if any, stays live.
                var ssl = await AuthenticateServerAsync(tcp, remote, ct);
                if (ssl is null)
                {
                    try { tcp.Dispose(); } catch { /* ignore */ }
                    return;
                }
                stream = ssl;
            }
            else
            {
                stream = tcp.GetStream();
            }

            await AdoptAsync(seq, tcp, stream, remote);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[TCP:{Link}] Failed to adopt connection from {Remote} (seq {Seq})",
                Name, remote, seq);
            try { tcp.Dispose(); } catch { /* ignore */ }
        }
    }

    // --- Client mode ---------------------------------------------------------------------

    private async Task DialLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!IsConnected)
            {
                try
                {
                    await DialOnceAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[TCP:{Link}] Dial to {Host}:{Port} failed — retrying in {Secs}s",
                        Name, _settings.Host, _settings.Port, _settings.ReconnectIntervalSeconds);
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _settings.ReconnectIntervalSeconds)), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("[TCP:{Link}] Dial loop ended", Name);
    }

    private async Task DialOnceAsync(CancellationToken ct)
    {
        _logger.LogInformation("[TCP:{Link}] Dialing {Host}:{Port} ...", Name, _settings.Host, _settings.Port);

        var tcp = new TcpClient();
        var seq = Interlocked.Increment(ref _acceptSeq);
        string remote;
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(_settings.Tls.HandshakeTimeoutMs);
            await tcp.ConnectAsync(_settings.Host, _settings.Port, connectCts.Token);

            remote = SafeRemote(tcp);
            _logger.LogInformation("[TCP:{Link}] TCP established to {Remote} (local {Local})",
                Name, remote, tcp.Client.LocalEndPoint?.ToString() ?? "(unknown)");

            Stream stream;
            if (_settings.Tls.Enabled)
            {
                var ssl = await AuthenticateClientAsync(tcp, remote, ct);
                if (ssl is null)
                {
                    tcp.Dispose();
                    return;
                }
                stream = ssl;
            }
            else
            {
                stream = tcp.GetStream();
            }

            await AdoptAsync(seq, tcp, stream, remote);
        }
        catch
        {
            try { tcp.Dispose(); } catch { /* ignore */ }
            throw;
        }

        await FireConnectedAsync(remote);
    }

    /// <summary>
    /// Runs the sign-on for a freshly established connection. Awaited inline by the dial loop so a
    /// redial cannot race an outstanding logon.
    /// </summary>
    private async Task FireConnectedAsync(string remote)
    {
        var callback = Connected;
        if (!_settings.RequiresLogon || callback is null)
        {
            MarkLogonComplete();
            return;
        }

        _logger.LogInformation("[TCP:{Link}] Logon required — invoking sign-on for {Remote}", Name, remote);

        bool ok;
        try
        {
            ok = await callback(this);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[TCP:{Link}] Sign-on callback threw for {Remote}", Name, remote);
            ok = false;
        }

        if (ok)
        {
            MarkLogonComplete();
            _logger.LogInformation("[TCP:{Link}] READY — logon complete for {Remote}", Name, remote);
        }
        else
        {
            _logger.LogWarning("[TCP:{Link}] Logon FAILED for {Remote} — tearing down, will redial in {Secs}s",
                Name, remote, _settings.ReconnectIntervalSeconds);
            DisposeConnection("logon-failed");
        }
    }

    // --- Connection adoption -------------------------------------------------------------

    private async Task AdoptAsync(long seq, TcpClient tcp, Stream stream, string remote)
    {
        await _adoptLock.WaitAsync(CancellationToken.None);
        try
        {
            if (seq < _adoptedSeq)
            {
                _logger.LogWarning(
                    "[TCP:{Link}] Dropping connection seq {Seq} from {Remote} — newer peer already adopted (seq {Adopted})",
                    Name, seq, remote, _adoptedSeq);
                try { stream.Dispose(); } catch { /* ignore */ }
                try { tcp.Dispose(); } catch { /* ignore */ }
                return;
            }
            _adoptedSeq = seq;

            if (_client is not null)
                _logger.LogInformation(
                    "[TCP:{Link}] Evicting previous peer {OldRemote} (generation {OldGen}) — replaced by {Remote}",
                    Name, _remote, Interlocked.Read(ref _generation), remote);

            // Single active peer — replace any previous (possibly stale) connection.
            // The generation counter stops the OLD connection's read loop (which may still be
            // unwinding on a background task) from later tearing down THIS new connection's state.
            DisposeConnection("evicted");

            var myGeneration = Interlocked.Increment(ref _generation);
            _client = tcp;
            _stream = stream;
            _remote = remote;

            _connectionCts = new CancellationTokenSource();
            var loopCt = _connectionCts.Token;
            _readLoopTask = Task.Run(() => ReadLoopAsync(stream, loopCt, myGeneration), CancellationToken.None);

            _logger.LogInformation("[TCP:{Link}] CONNECTED — active peer {Remote}, generation {Gen}",
                Name, remote, myGeneration);

            _connectedTcs.TrySetResult(true);
        }
        finally
        {
            _adoptLock.Release();
        }
    }

    private void MarkLogonComplete()
    {
        _logonComplete = true;
        _logonTcs.TrySetResult(true);
    }

    // --- Send ----------------------------------------------------------------------------

    /// <summary>
    /// Sends a raw ISO 8583 message and waits for the matching response via the read loop.
    /// Used for 0200 -> 0210, 0400 -> 0410 and the participant-initiated 0800 echo.
    /// </summary>
    public async Task<byte[]> SendAndWaitAsync(byte[] messageBytes, CancellationToken ct)
    {
        // Deliberately OUTSIDE _responseLock: if a transaction took the lock and then parked here,
        // the sign-on would queue behind it and the transaction would reach PayNet first.
        await EnsureReadyAsync(ct);
        return await SendHandshakeAsync(messageBytes, ct);
    }

    /// <summary>
    /// Sends and waits without the readiness gate — for the sign-on itself, which cannot wait
    /// for its own completion.
    /// </summary>
    public async Task<byte[]> SendHandshakeAsync(byte[] messageBytes, CancellationToken ct)
    {
        await _responseLock.WaitAsync(ct);
        long generation = -1;
        try
        {
            await EnsureConnectedAsync(ct);
            generation = Interlocked.Read(ref _generation);

            await _writeLock.WaitAsync(ct);
            try
            {
                var header    = PayNetHeader.ForMessage(messageBytes);
                var wireBytes = header.Prepend(messageBytes);

                // Financial requests only. The logon and echo leave through this path too, but
                // NetworkManagementHandler already dumps those alongside their STAN — dumping here
                // as well would print every sign-on exchange twice.
                if (_settings.LogAllIsoTraffic && !IsNetworkManagement(Mti(messageBytes)))
                    LogFrameDump("Outbound", Mti(messageBytes), wireBytes);

                await TcpFraming.WriteFrameAsync(_stream!, wireBytes, ct);
            }
            finally
            {
                _writeLock.Release();
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_settings.TimeoutMs);
            try
            {
                return await _responseChannel.Reader.ReadAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning("[TCP:{Link}] Request timed out after {Ms}ms waiting on {Remote}",
                    Name, _settings.TimeoutMs, _remote);
                DisposeConnectionForGeneration(generation, "response-timeout");
                throw new TimeoutException(
                    $"PayNet link '{Name}' ({_settings.Host}:{_settings.Port}) did not respond within {_settings.TimeoutMs}ms.");
            }
            catch (ChannelClosedException)
            {
                throw new IOException($"PayNet link '{Name}' connection closed while waiting for response.");
            }
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "[TCP:{Link}] Connection to {Remote} lost, will reconnect on next message",
                Name, _remote);
            if (generation < 0) DisposeConnection("send-failed");
            else DisposeConnectionForGeneration(generation, "send-failed");
            throw;
        }
        finally
        {
            _responseLock.Release();
        }
    }

    /// <summary>
    /// Sends a raw ISO 8583 message without waiting for a response.
    /// Used to send 0810/0830/0510 replies to PayNet-initiated 0800/0820/0500 messages.
    /// May be called from the read loop callback safely (uses _writeLock, not _responseLock), and
    /// is never gated on logon so a reply always goes out.
    /// </summary>
    public async Task SendAsync(byte[] messageBytes, CancellationToken ct)
    {
        if (_stream is null) return;
        var generation = Interlocked.Read(ref _generation);

        await _writeLock.WaitAsync(ct);
        try
        {
            if (_stream is null) return;
            var header = PayNetHeader.ForMessage(messageBytes);
            var wireBytes = header.Prepend(messageBytes);

            if (_settings.LogNetworkManagementHex || _settings.LogAllIsoTraffic)
            {
                // wireBytes still carry the header, so the dump reports it as observed rather
                // than derived — these are the exact bytes about to be written.
                LogFrameDump("Outbound", Mti(messageBytes), wireBytes);
            }

            await TcpFraming.WriteFrameAsync(_stream, wireBytes, ct);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "[TCP:{Link}] Send failed to {Remote}", Name, _remote);
            DisposeConnectionForGeneration(generation, "send-failed");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // --- Waiting -------------------------------------------------------------------------

    /// <summary>Waits until the link is started and a peer is connected.</summary>
    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        EnsureStarted();
        if (IsConnected) return;

        var tcs = _connectedTcs;
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        await tcs.Task;
    }

    /// <summary>Waits until a peer is connected AND, if this link signs on, the logon is acknowledged.</summary>
    private async Task EnsureReadyAsync(CancellationToken ct)
    {
        await EnsureConnectedAsync(ct);
        if (!_settings.RequiresLogon || _logonComplete) return;

        var tcs = _logonTcs;
        _logger.LogDebug("[TCP:{Link}] Send parked — waiting for logon on {Remote}", Name, _remote);

        // The timeout must not cancel _logonTcs itself — that TCS is shared by every parked sender
        // and by the sign-on, so poisoning it would strand the whole session. Race a delay instead.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_settings.TimeoutMs);

        var completed = await Task.WhenAny(tcs.Task, Task.Delay(Timeout.Infinite, timeoutCts.Token));
        if (completed != tcs.Task)
        {
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException(
                $"PayNet link '{Name}' did not complete logon within {_settings.TimeoutMs}ms.");
        }

        // Observe the result — faults with IOException when the link was torn down while parked.
        await tcs.Task;
    }

    // --- Read loop -----------------------------------------------------------------------

    private async Task ReadLoopAsync(Stream stream, CancellationToken ct, long generation)
    {
        var remote = _remote;
        var reason = "read-loop-ended";
        _logger.LogInformation("[TCP:{Link}] Read loop started for {Remote} (generation {Gen})",
            Name, remote, generation);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                byte[]? frame;
                try
                {
                    frame = await TcpFraming.ReadFrameAsync(stream, ct);
                }
                catch (OperationCanceledException)
                {
                    reason = "cancelled";
                    break;
                }
                catch (Exception ex)
                {
                    reason = "read-error";
                    _logger.LogWarning(ex, "[TCP:{Link}] DISCONNECTED — read error from {Remote} (generation {Gen})",
                        Name, remote, generation);
                    break;
                }

                if (frame is null)
                {
                    reason = "peer-closed";
                    _logger.LogInformation("[TCP:{Link}] DISCONNECTED — {Remote} closed the connection (generation {Gen})",
                        Name, remote, generation);
                    break;
                }

                byte[] isoBody;
                try
                {
                    isoBody = PayNetHeader.StripHeader(frame);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[TCP:{Link}] Malformed frame (bad header) from {Remote}", Name, remote);
                    continue;
                }

                if (isoBody.Length < 4) continue;

                var mtiStr = Encoding.ASCII.GetString(isoBody, 0, 4);

                if (mtiStr is "0800" or "0820" or "0821" or "0500")
                {
                    // The whole frame, header included — PayNet's New Key arrives here, and a
                    // single hex string had to be decoded by hand to see which key it carried.
                    if (_settings.LogNetworkManagementHex || _settings.LogAllIsoTraffic)
                        LogFrameDump("Inbound", mtiStr, frame);

                    var handler = UnsolicitedMessageReceived;
                    if (handler is not null)
                    {
                        try
                        {
                            var msg = Iso8583Parser.Parse(isoBody, PaynetFieldSchema.Fields);
                            await handler(msg, this);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "[TCP:{Link}] Unsolicited handler failed for {Mti}", Name, mtiStr);
                        }
                    }
                    else
                    {
                        _logger.LogWarning("[TCP:{Link}] Received unsolicited {Mti} but no handler is registered",
                            Name, mtiStr);
                    }
                }
                else
                {
                    // Financial responses, which nothing else logs. An 0810 answering our own logon
                    // or echo also lands here and is dumped by NetworkManagementHandler instead,
                    // with its STAN, so it is skipped rather than printed twice.
                    if (_settings.LogAllIsoTraffic && !IsNetworkManagement(mtiStr))
                        LogFrameDump("Inbound", mtiStr, frame);

                    // Response to our in-flight request — hand off to SendHandshakeAsync
                    try
                    {
                        await _responseChannel.Writer.WriteAsync(isoBody, ct);
                    }
                    catch (ChannelClosedException)
                    {
                        reason = "channel-closed";
                        break;
                    }
                }
            }
        }
        finally
        {
            _logger.LogInformation("[TCP:{Link}] Read loop ended for {Remote} (generation {Gen}, reason={Reason})",
                Name, remote, generation, reason);
            DisposeConnectionForGeneration(generation, reason);
        }
    }

    private static string Mti(byte[] isoBody) =>
        isoBody.Length >= 4 ? Encoding.ASCII.GetString(isoBody, 0, 4) : "????";

    /// <summary>
    /// Network management and its responses. LogNetworkManagementHex covers these; LogAllIsoTraffic
    /// widens the dump to everything else.
    /// </summary>
    private static bool IsNetworkManagement(string mti) =>
        mti is "0800" or "0810" or "0820" or "0821" or "0830" or "0500" or "0510";

    private void LogFrameDump(string direction, string mti, byte[] frame) =>
        _logger.LogInformation("[TCP:{Link}] {Direction} {Mti} — {Len} bytes{Nl}{Detail}",
            Name, direction, mti, frame.Length, Environment.NewLine, IsoText.Describe(frame));

    // --- Teardown ------------------------------------------------------------------------

    /// <summary>
    /// Tears down the connection state associated with <paramref name="generation"/>, but only if a
    /// newer connection hasn't already taken over — protects against a stale connection's failure
    /// handler (read loop end, write error, response timeout) racing with a fresh connection
    /// having already replaced it.
    /// </summary>
    private void DisposeConnectionForGeneration(long generation, string reason)
    {
        if (Interlocked.Read(ref _generation) == generation)
            DisposeConnection(reason);
    }

    /// <summary>
    /// Disposes the current peer connection and resets per-connection state (not the listener or
    /// dial loop). Safe to call multiple times and from any thread. Unconditional — callers that
    /// only know about a specific past connection should use <see cref="DisposeConnectionForGeneration"/>.
    /// </summary>
    public void DisposeConnection() => DisposeConnection("external");

    private void DisposeConnection(string reason)
    {
        var hadConnection = _client is not null;
        if (hadConnection)
            _logger.LogInformation(
                "[TCP:{Link}] Connection torn down (generation {Gen}, reason={Reason}, wasReady={WasReady}, peer={Remote})",
                Name, Interlocked.Read(ref _generation), reason, IsReady, _remote);

        try { _connectionCts?.Cancel(); } catch { /* ignore */ }
        try { _connectionCts?.Dispose(); } catch { /* ignore */ }
        _connectionCts = null;
        _readLoopTask = null;

        try { _stream?.Dispose(); } catch { /* ignore */ }
        try { _client?.Dispose(); } catch { /* ignore */ }
        _stream = null;
        _client = null;
        if (hadConnection) _remote = "(none)";

        // Fail anything parked waiting for this session's logon, then re-arm for the next session.
        // Without this a send parked in EnsureReadyAsync would wait on an orphaned TCS forever.
        _logonComplete = false;
        var staleLogon = _logonTcs;
        if (staleLogon.TrySetException(
                new IOException($"PayNet link '{Name}' torn down before logon completed ({reason}).")))
        {
            // Observe the fault so it never surfaces as an unobserved task exception.
            _ = staleLogon.Task.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        _logonTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Complete the old channel so any blocked ReadAsync unblocks with an exception,
        // then allocate a fresh channel for the next connection.
        _responseChannel.Writer.TryComplete();
        _responseChannel = Channel.CreateBounded<byte[]>(1);

        // Reset the connection signal so the next EnsureConnectedAsync waits for a fresh peer.
        if (_connectedTcs.Task.IsCompleted)
            _connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void Dispose()
    {
        DisposeConnection("dispose");

        try { _linkCts?.Cancel(); } catch { /* ignore */ }
        try { _linkCts?.Dispose(); } catch { /* ignore */ }
        _linkCts = null;

        try { _listener?.Stop(); } catch { /* ignore */ }
        _listener = null;

        try { _tlsCert?.Dispose(); } catch { /* ignore */ }
        _tlsCert = null;

        _responseLock.Dispose();
        _writeLock.Dispose();
        _adoptLock.Dispose();

        _logger.LogInformation("[TCP:{Link}] Link disposed", Name);
    }

    // --- TLS -----------------------------------------------------------------------------

    private void LoadTlsMaterial()
    {
        if (!_settings.Tls.Enabled) return;

        if (!string.IsNullOrWhiteSpace(_settings.Tls.CertPath))
        {
            _tlsCert = LoadCertificate();
            _logger.LogInformation("[TCP:{Link}] Loaded TLS certificate {Subject} (thumbprint {Thumbprint}) from {Path}",
                Name, _tlsCert.Subject, _tlsCert.Thumbprint, _settings.Tls.CertPath);
        }

        if (!string.IsNullOrWhiteSpace(_settings.Tls.RootCaCertPath) && File.Exists(_settings.Tls.RootCaCertPath))
        {
            var ca = X509CertificateLoader.LoadCertificateFromFile(_settings.Tls.RootCaCertPath);
            _extraCerts.Add(ca);
            _logger.LogInformation("[TCP:{Link}] Loaded peer CA {Subject} (thumbprint {Thumbprint}) from {Path}",
                Name, ca.Subject, ca.Thumbprint, _settings.Tls.RootCaCertPath);
        }

        if (_settings.IsServer && _tlsCert is null)
            _logger.LogError(
                "[TCP:{Link}] ServerTls:Enabled is true but no CertPath is configured — handshakes will fail", Name);

        if (!_settings.IsServer && _settings.Tls.ValidateServerCertificate && _extraCerts.Count == 0)
            _logger.LogError(
                "[TCP:{Link}] Tls:ValidateServerCertificate is true but no RootCaCertPath was loaded — every handshake will fail",
                Name);
    }

    /// <summary>
    /// Loads the certificate named by Tls:CertPath. A .p12/.pfx is read as PKCS#12; any other
    /// extension is read as a PEM certificate and needs Tls:KeyPath beside it.
    ///
    /// The loader is chosen from the extension rather than from "is KeyPath set", because the
    /// Kubernetes deployment overrides CertPath to a .p12 by environment variable while KeyPath
    /// keeps whatever appsettings.json holds — keying off KeyPath would break the deployed link.
    /// </summary>
    private X509Certificate2 LoadCertificate()
    {
        const X509KeyStorageFlags flags =
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet;

        var certPath = _settings.Tls.CertPath;
        var ext = Path.GetExtension(certPath);

        if (ext.Equals(".p12", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".pfx", StringComparison.OrdinalIgnoreCase))
            return X509CertificateLoader.LoadPkcs12FromFile(certPath, _settings.Tls.CertPassword, flags);

        if (string.IsNullOrWhiteSpace(_settings.Tls.KeyPath))
            throw new InvalidOperationException(
                $"Tls:CertPath '{certPath}' is a PEM certificate and carries no private key. Set " +
                "Tls:KeyPath to the matching key, or point CertPath at a .p12/.pfx.");

        // CreateFromPemFile returns a certificate whose private key is ephemeral, which SslStream
        // refuses on Windows. Round-tripping through PKCS#12 gives it a key SslStream accepts and
        // keeps local Windows runs on the same path as the Linux pod.
        using var ephemeral = X509Certificate2.CreateFromPemFile(certPath, _settings.Tls.KeyPath);
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pkcs12), password: null, flags);
    }

    private async Task<SslStream?> AuthenticateServerAsync(TcpClient tcp, string remote, CancellationToken ct)
    {
        _logger.LogInformation("[TCP:{Link}] TLS handshake starting with {Remote} (clientCertRequired={Required}, timeout {Ms}ms)",
            Name, remote, _settings.Tls.RequireClientCertificate, _settings.Tls.HandshakeTimeoutMs);

        var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
        try
        {
            using var hs = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hs.CancelAfter(_settings.Tls.HandshakeTimeoutMs);

            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate              = _tlsCert,
                EnabledSslProtocols            = SslProtocols.Tls12,
                ClientCertificateRequired      = _settings.Tls.RequireClientCertificate,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback =
                    _settings.Tls.RequireClientCertificate ? ValidatePeer : null
            }, hs.Token);

            LogHandshakeOk(ssl, remote);
            return ssl;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("[TCP:{Link}] TLS handshake with {Remote} timed out after {Ms}ms — socket dropped",
                Name, remote, _settings.Tls.HandshakeTimeoutMs);
            try { ssl.Dispose(); } catch { /* ignore */ }
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[TCP:{Link}] TLS handshake FAILED with {Remote}: {Reason}",
                Name, remote, ex.Message);
            try { ssl.Dispose(); } catch { /* ignore */ }
            return null;
        }
    }

    private async Task<SslStream?> AuthenticateClientAsync(TcpClient tcp, string remote, CancellationToken ct)
    {
        var targetHost = string.IsNullOrWhiteSpace(_settings.Tls.TargetHost)
            ? _settings.Host
            : _settings.Tls.TargetHost;

        _logger.LogInformation(
            "[TCP:{Link}] TLS handshake starting with {Remote} (targetHost={Target}, clientCert={HasCert}, validateServerCert={Validate}, timeout {Ms}ms)",
            Name, remote, targetHost, _tlsCert is not null, _settings.Tls.ValidateServerCertificate,
            _settings.Tls.HandshakeTimeoutMs);

        var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
        try
        {
            using var hs = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hs.CancelAfter(_settings.Tls.HandshakeTimeoutMs);

            var options = new SslClientAuthenticationOptions
            {
                TargetHost                     = targetHost,
                EnabledSslProtocols            = SslProtocols.Tls12,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                // PayNet may present a certificate we have no CA for. When validation is off the
                // connection is still TLS 1.2 encrypted; it is simply not authenticated.
                RemoteCertificateValidationCallback =
                    _settings.Tls.ValidateServerCertificate ? ValidatePeer : AcceptAnyPeer
            };

            // PayNet may not require mutual TLS — only offer a client certificate if one is configured.
            if (_tlsCert is not null)
            {
                options.ClientCertificates = new X509CertificateCollection { _tlsCert };
                options.LocalCertificateSelectionCallback = (_, _, _, _, _) => _tlsCert;
            }

            await ssl.AuthenticateAsClientAsync(options, hs.Token);

            LogHandshakeOk(ssl, remote);
            return ssl;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("[TCP:{Link}] TLS handshake with {Remote} timed out after {Ms}ms — socket dropped",
                Name, remote, _settings.Tls.HandshakeTimeoutMs);
            try { ssl.Dispose(); } catch { /* ignore */ }
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[TCP:{Link}] TLS handshake FAILED with {Remote}: {Reason}",
                Name, remote, ex.Message);

            // A peer that demands mutual TLS reports it as alert 40 under TLS 1.2 and alert 116
            // under TLS 1.3; neither names the cause in the OpenSSL text. PayNet UAT is such a peer.
            if (_tlsCert is null)
                _logger.LogWarning(
                    "[TCP:{Link}] No client certificate is configured — if the peer requires mutual TLS this is the cause. Set Client:Tls:CertPath.",
                    Name);

            try { ssl.Dispose(); } catch { /* ignore */ }
            return null;
        }
    }

    private void LogHandshakeOk(SslStream ssl, string remote)
    {
        X509Certificate2? peer = null;
        try
        {
            if (ssl.RemoteCertificate is not null) peer = new X509Certificate2(ssl.RemoteCertificate);
            _logger.LogInformation(
                "[TCP:{Link}] TLS handshake OK with {Remote} — {Protocol} {Cipher}, peer={PeerSubject} thumbprint={PeerThumbprint}",
                Name, remote, ssl.SslProtocol, ssl.NegotiatedCipherSuite,
                peer?.Subject ?? "(none)", peer?.Thumbprint ?? "(none)");
        }
        finally
        {
            peer?.Dispose();
        }
    }

    /// <summary>
    /// Accepts the peer certificate without checking it — used when Tls:ValidateServerCertificate is
    /// false. Logs only when the certificate would otherwise have been rejected, so a genuinely valid
    /// peer stays quiet while an unverified one is auditable in the pod log.
    /// </summary>
    private bool AcceptAnyPeer(object sender, X509Certificate? peer, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors != SslPolicyErrors.None)
            _logger.LogWarning(
                "[TCP:{Link}] Peer certificate NOT verified ({Errors}) — Tls:ValidateServerCertificate is false",
                Name, errors);

        return true;
    }

    /// <summary>
    /// Validates the peer chain against the configured CA. Unlike an accept-anything callback, a
    /// chain that only builds thanks to AllowUnknownCertificateAuthority must still terminate in
    /// the CA this link was configured with.
    /// </summary>
    private bool ValidatePeer(object sender, X509Certificate? peer, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return true;

        if (peer is null || chain is null)
        {
            _logger.LogWarning("[TCP:{Link}] Peer certificate validation failed: {Errors} (no certificate/chain)",
                Name, errors);
            return false;
        }

        if (_extraCerts.Count == 0)
        {
            _logger.LogWarning(
                "[TCP:{Link}] Peer certificate validation failed: {Errors} and no RootCaCertPath is configured", Name, errors);
            return false;
        }

        chain.ChainPolicy.ExtraStore.AddRange(_extraCerts);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationFlags = _settings.Tls.AllowUnknownCertificateAuthority
            ? X509VerificationFlags.AllowUnknownCertificateAuthority
            : X509VerificationFlags.NoFlag;

        using var peerCert = new X509Certificate2(peer);
        if (!chain.Build(peerCert))
        {
            _logger.LogWarning("[TCP:{Link}] Peer certificate chain build failed for {Subject}: {Status}",
                Name, peerCert.Subject,
                string.Join(", ", chain.ChainStatus.Select(s => s.StatusInformation.Trim())));
            return false;
        }

        var root = chain.ChainElements[^1].Certificate;
        var pinned = _extraCerts.Cast<X509Certificate2>()
            .Any(c => string.Equals(c.Thumbprint, root.Thumbprint, StringComparison.OrdinalIgnoreCase));

        if (!pinned)
            _logger.LogWarning("[TCP:{Link}] Peer chain root {Root} does not match the configured CA — rejected",
                Name, root.Subject);

        return pinned;
    }

    private static string SafeRemote(TcpClient tcp)
    {
        try { return tcp.Client.RemoteEndPoint?.ToString() ?? "(unknown)"; }
        catch { return "(unknown)"; }
    }
}
