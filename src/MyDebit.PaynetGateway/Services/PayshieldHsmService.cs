using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MyDebit.PaynetGateway.Options;
using MyDebit.PaynetIso8583;
using StackExchange.Redis;

namespace MyDebit.PaynetGateway.Services;

public sealed class PayshieldHsmService : IHsmService, IDisposable
{
    private const string RedisKeyUnderLmk = "hsm:keyunderlmk";

    private readonly HsmOptions _options;
    private readonly ILogger<PayshieldHsmService> _logger;
    private readonly IConnectionMultiplexer _redis;
    private TcpClient?  _tcp;
    private Stream?     _stream;
    private X509Certificate2? _clientCert;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _keyUnderLmk;   // never logged; persisted to Redis as an LMK-wrapped reference, not raw key material
    private bool _hsmUp = true;     // optimistic default, matches NetworkManagementHandler's _wasConnected

    public Func<bool, Task>? ConnectionStateChanged { get; set; }

    public PayshieldHsmService(IOptions<HsmOptions> options, ILogger<PayshieldHsmService> logger, IConnectionMultiplexer redis)
    {
        _options = options.Value;
        _logger  = logger;
        _redis   = redis;
    }

    public async Task<HsmLoadResult> LoadKeyAsync(string tr31KeyBlock, string checkDigits, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_options.KekUnderLmk))
        {
            _logger.LogWarning("[HSM] KekUnderLmk not configured — cannot import New Key");
            return new HsmLoadResult(false, "");
        }
        var command = BuildA6Command(_options.HeaderId, tr31KeyBlock, _options.KekUnderLmk);
        var rb = await SendCommandAsync(command, ct);
        var (rc, keyUnderLmk, kcv) = ParseA7Response(rb);
        if (rc != "00")
        {
            _logger.LogWarning("[HSM] A6 ImportKey rc={RC} ({Desc})", rc, PayshieldErrorCodes.Describe(rc));
            return new HsmLoadResult(false, "");
        }
        _keyUnderLmk = keyUnderLmk;
        await PersistKeyUnderLmkAsync(keyUnderLmk);
        _logger.LogInformation("[HSM] A6 ImportKey rc=00 kcv={KCV}", kcv);
        return new HsmLoadResult(true, kcv);
    }


    public async Task<HsmProbeResult> ProbeZmkKeyImportAsync(string keyUnderZmk, string p53KeyType,
        string expectedCheckDigits, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(_options.KekUnderLmk))
            return Report("--", "no Hsm:KekUnderLmk configured — nothing to unwrap the key with", "");

        if (string.IsNullOrEmpty(keyUnderZmk))
            return Report("--", "CSM carried no KD/ value", "");

        byte[] rb;
        try
        {
            rb = await SendCommandAsync(
                BuildA6ZmkCommand(_options.HeaderId, keyUnderZmk, p53KeyType, _options.KekUnderLmk), ct);
        }
        catch (Exception ex)
        {
            // A probe must never take the 0810 down with it — the reply still has to reach PayNet.
            return Report("--", $"no response from the HSM: {ex.Message}", "");
        }

        // rc is read straight off the response: an error reply carries no key or KCV, so
        // ParseA7Response is only safe once rc is known to be "00".
        var rc = rb.Length >= 8 ? Encoding.ASCII.GetString(rb, 6, 2) : "??";
        if (rc != "00")
            return Report(rc, PayshieldErrorCodes.Describe(rc), "");

        try
        {
            var (_, _, kcv) = ParseA7Response(rb);
            return Report(rc, PayshieldErrorCodes.Describe(rc), kcv);
        }
        catch (Exception ex)
        {
            return Report(rc, $"rc=00 but the response did not parse: {ex.Message}", "");
        }

        HsmProbeResult Report(string code, string description, string kcv)
        {
            // S-120 carries four significant check digits; PayNet zero-pads the last two.
            var match = kcv.Length >= 4 && expectedCheckDigits.Length >= 4
                        && kcv.StartsWith(expectedCheckDigits[..4], StringComparison.OrdinalIgnoreCase);

            _logger.LogInformation(
                "[HSM] A6 probe (import key from under ZMK) KeyType={KeyType} rc={RC} ({Desc}) "
              + "kcv={Kcv} expectedS120={Expected} match={Match} — key DISCARDED, not stored",
                p53KeyType, code, description, kcv.Length > 0 ? kcv : "(none)",
                expectedCheckDigits.Length > 0 ? expectedCheckDigits : "(none)", match);

            return new HsmProbeResult(code, description, kcv, match);
        }
    }

    public async Task<string?> GenerateMacAsync(string macDataBuffer, CancellationToken ct = default)
    {
        var keyUnderLmk = await GetKeyUnderLmkAsync();
        if (keyUnderLmk is null)
        {
            _logger.LogInformation("[HSM] No key loaded yet — cannot generate MAC");
            return null;
        }
        var command = BuildM6Command(_options.HeaderId, keyUnderLmk, macDataBuffer);
        var rb = await SendCommandAsync(command, ct);
        var (rc, mac) = ParseM7Response(rb);
        _logger.LogInformation("[HSM] M6 GenerateMAC bufferLen={Len} rc={RC}", macDataBuffer.Length, rc);
        if (rc != "00")
            throw new InvalidOperationException($"HSM M6 GenerateMAC failed rc={rc} ({PayshieldErrorCodes.Describe(rc)})");
        return mac;
    }

    public async Task<bool> VerifyMacAsync(string macDataBuffer, string receivedMac, CancellationToken ct = default)
    {
        var keyUnderLmk = await GetKeyUnderLmkAsync();
        if (keyUnderLmk is null)
        {
            _logger.LogWarning("[HSM] No key loaded yet — cannot verify MAC");
            return false;
        }
        var command = BuildM8Command(_options.HeaderId, keyUnderLmk, macDataBuffer, receivedMac);
        var rb = await SendCommandAsync(command, ct);
        var rc = ParseM9Rc(rb);
        if (rc != "00")
            _logger.LogWarning("[HSM] M8 VerifyMAC FAILED rc={RC} ({Desc})", rc, PayshieldErrorCodes.Describe(rc));
        return rc == "00";
    }

    // Rehydrates _keyUnderLmk from Redis after a process restart (the physical HSM keeps the
    // key under LMK indefinitely; only this process's in-memory reference is lost on restart).
    // Returns null if no key has been loaded yet (before the first successful New Key exchange) —
    // callers must treat this as a normal "not ready yet" state, not an error.
    // Public for unit tests.
    public async Task<string?> GetKeyUnderLmkAsync()
    {
        if (_keyUnderLmk is not null) return _keyUnderLmk;
        try
        {
            var db = _redis.GetDatabase();
            var stored = await db.StringGetAsync(RedisKeyUnderLmk);
            if (stored.HasValue) _keyUnderLmk = (string)stored!;
        }
        catch (RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "[HSM] Redis unavailable — cannot rehydrate key reference");
        }
        return _keyUnderLmk;
    }

    public async Task ClearPersistedKeyAsync(CancellationToken ct = default)
    {
        _keyUnderLmk = null;
        try
        {
            var db = _redis.GetDatabase();
            await db.KeyDeleteAsync(RedisKeyUnderLmk);
            _logger.LogInformation("[HSM] Cleared persisted key reference ({Key}) — awaiting New Key from PayNet",
                RedisKeyUnderLmk);
        }
        catch (RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "[HSM] Redis unavailable — persisted key reference NOT cleared");
        }
    }

    // Best-effort: a Redis outage must not fail an otherwise-successful HSM key load.
    // Public for unit tests.
    public async Task PersistKeyUnderLmkAsync(string keyUnderLmk)
    {
        try
        {
            var db = _redis.GetDatabase();
            await db.StringSetAsync(RedisKeyUnderLmk, keyUnderLmk);
        }
        catch (RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "[HSM] Redis unavailable — key reference not persisted");
        }
    }

    private async Task<byte[]> SendCommandAsync(string command, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            await EnsureConnectedAsync(ct);

            // Write/read had no timeout here — only EnsureConnectedAsync's initial connect did.
            // _tcp.Connected only reflects the last I/O result, so a socket silently killed by a
            // NAT/firewall idle timeout (no FIN/RST) still reports "connected": WriteAsync could
            // succeed into the OS buffer while ReadExactAsync then awaited a response that would
            // never arrive, forever — holding _lock and wedging every subsequent HSM command
            // (New Key import AND the periodic Echo's MAC) with no exception, no log, no recovery
            // short of a pod restart (live incident 2026-08-31 → 2026-09-01, gateway 1.0.15).
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_options.CommandTimeoutMs);
            try
            {
                if (_options.LogCommands)
                    _logger.LogInformation("[HSM] -> {Command}  ({Len} chars)",
                        RedactKeyMaterial(command), command.Length);

                await _stream!.WriteAsync(BuildFrame(command), timeoutCts.Token);
                await _stream.FlushAsync(timeoutCts.Token);

                var lenBuf = new byte[2];
                await ReadExactAsync(_stream, lenBuf, timeoutCts.Token);
                var responseLen = (lenBuf[0] << 8) | lenBuf[1];

                var response = new byte[responseLen];
                await ReadExactAsync(_stream, response, timeoutCts.Token);

                // Verbatim: the response is what tells us whether the command was understood, and
                // an rc alone has never been enough to work out why a format was rejected.
                if (_options.LogCommands)
                    _logger.LogInformation("[HSM] <- {Response}  ({Len} bytes) hex={Hex}",
                        IsoText.Printable(response), response.Length, Convert.ToHexString(response));

                MarkRecovered();
                return response;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"HSM command to {_options.Host}:{_options.Port} did not complete within {_options.CommandTimeoutMs}ms.");
            }
        }
        catch (Exception ex)
        {
            DisposeConnection();
            MarkDown(ex);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    // Edge-triggered connectivity signal — fires ConnectionStateChanged once per up/down
    // transition, not on every failed/succeeded command. The callback is invoked as a detached
    // task (not awaited) so a slow Kafka publish downstream never extends how long this method
    // holds _lock, which already serializes every HSM command (New Key import, echo/transaction
    // MAC) — only the cheap in-memory _hsmUp flip happens while the lock is held.
    private void MarkDown(Exception ex)
    {
        if (!_hsmUp) return;
        _hsmUp = false;
        _logger.LogError(ex, "[HSM] Connection to {Host}:{Port} appears DOWN", _options.Host, _options.Port);
        var cb = ConnectionStateChanged;
        if (cb is not null) _ = InvokeCallbackSafelyAsync(cb, false);
    }

    private void MarkRecovered()
    {
        if (_hsmUp) return;
        _hsmUp = true;
        _logger.LogInformation("[HSM] Connection to {Host}:{Port} recovered", _options.Host, _options.Port);
        var cb = ConnectionStateChanged;
        if (cb is not null) _ = InvokeCallbackSafelyAsync(cb, true);
    }

    private async Task InvokeCallbackSafelyAsync(Func<bool, Task> cb, bool connected)
    {
        try { await cb(connected); }
        catch (Exception ex) { _logger.LogWarning(ex, "[HSM] ConnectionStateChanged callback failed"); }
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (_stream is not null && _tcp?.Connected == true) return;

        DisposeConnection();

        _tcp = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_options.CommandTimeoutMs);
        await _tcp.ConnectAsync(_options.Host, _options.Port, timeoutCts.Token);

        if (!_options.TlsEnabled)
        {
            _stream = _tcp.GetStream();
            _logger.LogInformation("[HSM] Connected (plain TCP) to {Host}:{Port}", _options.Host, _options.Port);
            return;
        }

        _clientCert = X509CertificateLoader.LoadPkcs12FromFile(
            _options.ClientCertPath, _options.ClientCertPassword,
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);

        var extraCerts = new X509Certificate2Collection();
        if (File.Exists(_options.RootCaCertPath)) extraCerts.Add(X509CertificateLoader.LoadCertificateFromFile(_options.RootCaCertPath));
        if (File.Exists(_options.SubCaCertPath))  extraCerts.Add(X509CertificateLoader.LoadCertificateFromFile(_options.SubCaCertPath));

        var ssl = new SslStream(_tcp.GetStream(), leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = _options.Host,
            EnabledSslProtocols = SslProtocols.Tls12,
            ClientCertificates = new X509CertificateCollection { _clientCert },
            LocalCertificateSelectionCallback = (_, _, _, _, _) => _clientCert,
            RemoteCertificateValidationCallback = (_, serverCert, chain, errors) =>
            {
                if (errors != SslPolicyErrors.None && chain is not null && serverCert is not null)
                {
                    chain.ChainPolicy.ExtraStore.AddRange(extraCerts);
                    chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
                    chain.ChainPolicy.RevocationMode    = X509RevocationMode.NoCheck;
                    chain.Build(new X509Certificate2(serverCert));
                }
                return true;
            }
        }, ct);

        _stream = ssl;
        _logger.LogInformation("[HSM] TLS connected to {Host}:{Port}", _options.Host, _options.Port);
    }

    private void DisposeConnection()
    {
        try { _stream?.Dispose(); } catch { }
        try { _tcp?.Dispose();   } catch { }
        _stream = null;
        _tcp    = null;
    }

    public void Dispose()
    {
        DisposeConnection();
        if (_clientCert is not null)
        {
            try
            {
                // Best-effort cleanup of ECDSA private key from CNG key store (Windows only).
                var ecdsa = _clientCert.GetECDsaPrivateKey();
                if (ecdsa is ECDsaCng cng) cng.Key.Delete();
            }
            catch { }
            _clientCert.Dispose();
            _clientCert = null;
        }
        _lock.Dispose();
    }

    // ── Static helpers (public for unit tests) ──────────────────────────────

    public static byte[] BuildFrame(string command)
    {
        var payload = Encoding.ASCII.GetBytes(command);
        var frame   = new byte[2 + payload.Length];
        frame[0] = (byte)(payload.Length >> 8);
        frame[1] = (byte)(payload.Length & 0xFF);
        payload.CopyTo(frame, 2);
        return frame;
    }

    // _keyUnderLmk starts with scheme tag: "U{32hex}" for Variant or "S{block}" for Key Block.
    // For Variant, KeyType=003 (TAK); for Key Block, KeyType=000 (scheme implicit in block header).
    // A6 command (Core Host Commands wiki ch3 §3.1): {headerId}A6 + KeyType(3) + ZMK(kek under LMK)
    // + 'R'+TR-31 block + KeyScheme(LMK). KeyType/scheme follow the KEK's leading tag:
    // 'S' tag ⇒ Key Block LMK (KeyType ignored, 'FFF'); otherwise Variant TAK ('003'/'U').
    public static string BuildA6Command(string headerId, string tr31KeyBlock, string kekUnderLmk)
        => kekUnderLmk.Length > 0 && kekUnderLmk[0] == 'S'
            ? $"{headerId}A6FFF{kekUnderLmk}R{tr31KeyBlock}S"
            : $"{headerId}A6003{kekUnderLmk}R{tr31KeyBlock}U";


    /// <summary>
    /// A6 Import Key for a key that arrived encrypted under the ZMK — PayNet's S-123 KD/ value —
    /// rather than inside a TR-31 key block. The type comes from P-53: "00" = PIN key, "01" = MAC.
    ///
    /// A bare key carries no header for the HSM to read a usage out of, so the usage has to be
    /// stated: a Key Block LMK ('S'-tagged KEK) takes it in a '#' key-block header the way A0 does,
    /// a Variant LMK in the 3-digit key type. The input key is tagged 'X' because Appendix G's A0
    /// sample shows PayNet's own key-under-ZMK carrying that scheme. Every piece of that is a first
    /// candidate rather than a certainty — which is why the probe logs each rc with its manual
    /// description, exactly as the A0 mode digit, the A9 leading 'R' and the M8 length were found.
    /// </summary>
    public static string BuildA6ZmkCommand(string headerId, string keyUnderZmk, string p53KeyType,
        string kekUnderLmk)
        => kekUnderLmk.Length > 0 && kekUnderLmk[0] == 'S'
            ? $"{headerId}A6FFF{kekUnderLmk}X{keyUnderZmk}S#{KeyBlockUsage(p53KeyType)}T2N00S00"
            : $"{headerId}A6{VariantKeyType(p53KeyType)}{kekUnderLmk}X{keyUnderZmk}U";

    /// <summary>Key Block usage per P-53 KeyType: "00" PIN key → 72 (Zone PIN), "01" MAC → M1.</summary>
    private static string KeyBlockUsage(string p53KeyType) => p53KeyType == "00" ? "72" : "M1";

    /// <summary>Variant LMK key type per P-53 KeyType: "00" PIN key → 001 (ZPK), "01" MAC → 003 (TAK).</summary>
    private static string VariantKeyType(string p53KeyType) => p53KeyType == "00" ? "001" : "003";

    /// <summary>
    /// Command text with every run of 16 or more hex characters replaced by its length. Those runs
    /// are the key blobs and the MAC data buffer — the first is key material, the second carries the
    /// PAN — while everything that diagnoses a format error (command code, mode flags, key type,
    /// scheme tags, delimiters) is short and survives untouched.
    /// </summary>
    public static string RedactKeyMaterial(string command) =>
        Regex.Replace(command, "[0-9A-Fa-f]{16,}", m => $"<hex:{m.Length}>");

    public static string BuildM6Command(string headerId, string keyUnderLmk, string macDataBuffer)
    {
        // Key Block LMK ('S' tag): KeyType must be 'FFF' — the real HSM rejects '000' with rc=05.
        var keyType = keyUnderLmk.Length > 0 && keyUnderLmk[0] == 'S' ? "FFF" : "003";
        var dataLen = macDataBuffer.Length.ToString("X4");
        return $"{headerId}M600111{keyType}{keyUnderLmk}{dataLen}{macDataBuffer}";
    }

    public static string BuildM8Command(string headerId, string keyUnderLmk, string macDataBuffer, string receivedMac)
    {
        var keyType = keyUnderLmk.Length > 0 && keyUnderLmk[0] == 'S' ? "FFF" : "003";
        // Message Length covers the Message field only — the MAC is a separate trailing field
        // (including it caused rc=15 "not enough data": the HSM ate the MAC as message bytes).
        var dataLen = macDataBuffer.Length.ToString("X4");
        return $"{headerId}M800111{keyType}{keyUnderLmk}{dataLen}{macDataBuffer}{receivedMac}";
    }

    // rb = response bytes — 2-byte length prefix already stripped by SendCommandAsync.
    // Layout: [0..3]=echo header, [4..5]=cmd code, [6..7]=RC, [8..]=payload, last 6=KCV.

    public static (string rc, string mac) ParseM7Response(byte[] rb)
    {
        // [6..7]=RC, [8..23]=MAC (16 hex chars)
        var rc = Encoding.ASCII.GetString(rb, 6, 2);
        if (rc != "00") return (rc, "");
        var mac = Encoding.ASCII.GetString(rb, 8, 16);
        return (rc, mac);
    }

    public static string ParseM9Rc(byte[] rb)
    {
        // [6..7]=RC
        return Encoding.ASCII.GetString(rb, 6, 2);
    }

    public static (string rc, string keyUnderLmk, string kcv) ParseA7Response(byte[] rb)
    {
        // [6..7]=RC, [8]=scheme tag, [9..N-7]=key data, [N-6..N-1]=KCV
        var rc = Encoding.ASCII.GetString(rb, 6, 2);
        if (rc != "00") return (rc, "", "");
        var keyUnderLmk = Encoding.ASCII.GetString(rb, 8, rb.Length - 8 - 6);
        var kcv         = Encoding.ASCII.GetString(rb, rb.Length - 6, 6);
        return (rc, keyUnderLmk, kcv);
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0)
                throw new EndOfStreamException("HSM connection closed unexpectedly.");
            offset += read;
        }
    }
}
