using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MyDebit.Contracts;
using MyDebit.Contracts.Events;
using MyDebit.PaynetGateway.Options;
using MyDebit.PaynetGateway.Services;
using MyDebit.PaynetGateway.Tcp;
using MyDebit.PaynetIso8583;

namespace MyDebit.PaynetGateway.Handlers;

/// <summary>
/// Handles PayNet-initiated network management flows:
///   1. Logon/Echo      — 0800 (S-70=001/301) → 0810
///   2. New Key         — 0800 (S-70=162)      → 0810, key loaded to HSM
///   3. Cutover         — 0800 (S-70=201)      → 0810, then 0500 reconciliation
///   4. Cutover SAF     — 0820/0821 (S-70=201) → 0830, no connection dispose
///   5. Logoff          — 0820/0821 (other)    → 0830, dispose connection
///   6. Reconciliation  — 0500                 → 0510
///   7. Logoff by PayNet — 0800 (S-70=002)     → 0810
///   8. Reconnect Loop  — polls IsConnected; on disconnect: ConnectAsync → wait for Logon → Echo
///   9. Sign-On         — participant-initiated 0800 (S-70=001) → 0810, once per client TCP session
///
/// Replies always go back out on the link the request arrived on (the "source" link), because the
/// gateway runs the inbound listener and the outbound client link at the same time.
///
/// All network events are published to network.events (not audit.events).
/// Cutover events additionally published to cutover.events.
/// Reconciliation events additionally published to reconciliation.events.
/// </summary>
public class NetworkManagementHandler
{
    private readonly IPaynetLink _link;
    private readonly RedisStanService _stanService;
    private readonly IHsmService _hsmService;
    private readonly IMacService _macService;
    private readonly int _echoIntervalSeconds;
    private readonly int _reconnectIntervalSeconds;
    private readonly int _logonWaitSeconds;
    private readonly bool _logNetworkManagementHex;
    private readonly int _timeZoneOffsetHours;
    private readonly string _logonAdditionalData;
    private readonly ILogger<NetworkManagementHandler> _logger;
    private bool _wasConnected = true;

    public NetworkManagementHandler(
        IPaynetLink link,
        RedisStanService stanService,
        IHsmService hsmService,
        IMacService macService,
        IOptions<PaynetGatewayOptions> options,
        ILogger<NetworkManagementHandler> logger)
    {
        _link                     = link;
        _stanService              = stanService;
        _hsmService               = hsmService;
        _macService               = macService;
        _echoIntervalSeconds      = options.Value.EchoIntervalSeconds;
        _reconnectIntervalSeconds = options.Value.ReconnectIntervalSeconds;
        _logonWaitSeconds         = options.Value.LogonWaitSeconds;
        _logNetworkManagementHex  = options.Value.LogNetworkManagementHex;
        _timeZoneOffsetHours      = options.Value.TimeZoneOffsetHours;
        _logonAdditionalData      = options.Value.LogonAdditionalData;
        _logger                   = logger;
    }

    // --- PayNet-initiated: called from TcpPaynetClient.UnsolicitedMessageReceived ---

    /// <param name="source">The link the message arrived on — every reply goes back out on it.</param>
    public async Task HandleAsync(Iso8583Message inbound, IPaynetLink source,
        IProducer<string, string> producer, CancellationToken ct)
    {
        switch (inbound.Mti)
        {
            case "0800":
                await Handle0800Async(inbound, source, producer, ct);
                break;
            case "0820":
            case "0821":
                await Handle0820Async(inbound, source, producer, ct);
                break;
            case "0500":
                await Handle0500Async(inbound, source, producer, ct);
                break;
            default:
                _logger.LogWarning("[NET] HandleAsync called with unexpected MTI={Mti} via {Link}",
                    inbound.Mti, source.Name);
                break;
        }
    }

    private async Task Handle0800Async(Iso8583Message request, IPaynetLink source,
        IProducer<string, string> producer, CancellationToken ct)
    {
        var stan     = request.Get(11) ?? "000000";
        var infoCode = request.Get(70) ?? "001"; // "001"=Logon, "002"=Logoff, "162"=NewKey, "201"=Cutover, "301"=Echo

        if (!await _macService.VerifyInboundMacAsync(request, PaynetFieldSchema.Fields, ct))
            _logger.LogWarning("[NET] MAC verification failed for inbound 0800 STAN={Stan} S70={Code}", stan, infoCode);

        if (infoCode == "162")
        {
            await HandleNewKeyAsync(request, source, stan, producer, ct);
            return;
        }

        if (infoCode == "201")
        {
            var cutResponse = new Iso8583Message { Mti = "0810" };
            cutResponse.Set(7,  TransmissionDateTime());
            cutResponse.Set(11, stan);
            cutResponse.Set(39, "00");
            cutResponse.Set(70, "201");
            await _macService.AppendMacAsync(cutResponse, PaynetFieldSchema.Fields, ct);
            await source.SendAsync(Iso8583Builder.Build(cutResponse, PaynetFieldSchema.Fields), ct);
            await HandleCutoverEventAsync(request, source, "0800", stan, producer, ct);
            return;
        }

        if (infoCode == "002")
        {
            var logoffResponse = new Iso8583Message { Mti = "0810" };
            logoffResponse.Set(7,  TransmissionDateTime());
            logoffResponse.Set(11, stan);
            logoffResponse.Set(39, "00");
            logoffResponse.Set(70, "002");
            await _macService.AppendMacAsync(logoffResponse, PaynetFieldSchema.Fields, ct);
            await source.SendAsync(Iso8583Builder.Build(logoffResponse, PaynetFieldSchema.Fields), ct);
            _logger.LogInformation("[NET] Received 0800 Logoff (S-70=002) STAN={Stan} → 0810 sent via {Link}",
                stan, source.Name);
            await PublishEventAsync(producer, "LogoffAcknowledged", stan, "00", ct);
            return;
        }

        var response = new Iso8583Message { Mti = "0810" };
        response.Set(7,  TransmissionDateTime());
        response.Set(11, stan);
        response.Set(39, "00");
        response.Set(70, infoCode);

        await _macService.AppendMacAsync(response, PaynetFieldSchema.Fields, ct);
        var bytes = Iso8583Builder.Build(response, PaynetFieldSchema.Fields);
        await source.SendAsync(bytes, ct);

        var eventType = infoCode == "001" ? "LogonAcknowledged" : "EchoAcknowledged";
        _logger.LogInformation("[NET] Received 0800 STAN={Stan} S70={Code} ({Type}) via {Link}, sent 0810",
            stan, infoCode, eventType, source.Name);
        await PublishEventAsync(producer, eventType, stan, "00", ct);
    }

    private async Task HandleNewKeyAsync(Iso8583Message request, IPaynetLink source, string stan,
        IProducer<string, string> producer, CancellationToken ct)
    {
        var keyBlock    = request.Get(110) ?? string.Empty;
        var csmData     = request.Get(123) ?? string.Empty;
        var checkDigits = request.Get(120) ?? string.Empty;

        // P-53 names what is being exchanged: KeyType 00=PIN key (ZPK), 01=MAC key; KeyDirection
        // 03=both. Spec 4.3.2 lists it on the 0810 as well, so it goes straight back unaltered.
        var control = request.Get(53) ?? string.Empty;

        var response = new Iso8583Message { Mti = "0810" };
        response.Set(7,  TransmissionDateTime());
        response.Set(11, stan);
        response.Set(70, "162");
        if (control.Length > 0)
            response.Set(53, control);

        string rc, hsmStatus, keyUsage, kcv = string.Empty;

        if (keyBlock.Length > 0)
        {
            // TR-31 key block stays in memory only — passed to HSM, never written to Kafka/DB/logs
            var hsmResult = await _hsmService.LoadKeyAsync(keyBlock, checkDigits, ct);
            hsmStatus = hsmResult.Success ? "loaded" : "failed";
            rc        = hsmResult.Success ? "00" : "05";
            kcv       = hsmResult.KeyCheckValue;
            keyUsage  = keyBlock.Length >= 7 ? keyBlock[5..7] : "??";
        }
        else
        {
            // ANSI X9.17 CSM (S-123) — what PayNet UAT actually sends, since it has us registered
            // as non-TR-31. The key inside KD/ is wrapped under the ZMK rather than in a key block,
            // and *storing* it needs the single working-key slot split first, or the PIN key would
            // overwrite the MAC key that follows it 0.3s later. The import is therefore probed and
            // discarded: the HSM's rc is the only thing that says whether the encoding is right.
            // The 0810 still carries the ESM the flow defines for "cannot process" (spec 6.2.2
            // step 2) — silence is what leaves PayNet resending into nothing.
            rc        = "05";
            hsmStatus = "not-imported";
            keyUsage  = control.Length >= 2 ? control[..2] : "??";

            var ksm = TryParseCsm(csmData, stan);
            if (ksm is not null)
                response.Set(123, new CryptographicServiceMessage(
                    MessageClass: "ESM",
                    Receiver:     ksm.Originator,
                    Originator:   ksm.Receiver,
                    ErrorCode:    CryptographicServiceMessage.ErrorCannotProcess).Format());

            HsmProbeResult? probe = null;
            if (!string.IsNullOrEmpty(ksm?.KeyData))
                probe = await _hsmService.ProbeZmkKeyImportAsync(ksm.KeyData, keyUsage, checkDigits, ct);

            if (probe is not null)
                hsmStatus = $"probe-rc-{probe.ResponseCode}";

            LogNewKeyDetail(stan, source, control, checkDigits, ksm, probe, rc, response.Get(123));
        }

        response.Set(39, rc);

        await _macService.AppendMacAsync(response, PaynetFieldSchema.Fields, ct);
        await source.SendAsync(Iso8583Builder.Build(response, PaynetFieldSchema.Fields), ct);

        // Publish metadata only — KeyBlock intentionally excluded (PCI-DSS)
        var evt = new NewKeyEvent(stan, keyUsage, checkDigits, kcv, hsmStatus, DateTime.UtcNow);
        await producer.ProduceAsync(
            KafkaTopics.KeyManagement,
            new Message<string, string> { Key = stan, Value = JsonSerializer.Serialize(evt) },
            ct);

        await PublishEventAsync(producer, "NewKeyReceived", stan, rc, ct);

        _logger.LogInformation("[NET] New Key 0800 STAN={Stan} KeyType={KeyType} Usage={Usage} HSM={Status} RC={RC} via {Link}",
            stan, control.Length >= 2 ? control[..2] : "??", keyUsage, hsmStatus, rc, source.Name);
    }

    /// <summary>
    /// Reads the KSM out of S-123. Returns null when it cannot be read, which drops S-123 from the
    /// 0810 entirely: an ESM needs RCV and ORG, and a CSM we could not parse leaves no identifiers
    /// to swap, so a field we know to be malformed would be worse than no field at all.
    /// </summary>
    private CryptographicServiceMessage? TryParseCsm(string csmData, string stan)
    {
        try
        {
            return CryptographicServiceMessage.Parse(csmData);
        }
        catch (FormatException ex)
        {
            _logger.LogWarning("[NET] New Key STAN={Stan} — S-123 is not a readable CSM: {Reason}",
                stan, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// The whole New Key exchange in one block: what PayNet said it was sending, what the HSM made
    /// of it, and what went back. KD is reported as a length and a type rather than a value — it is
    /// wrapped under the ZMK rather than clear, but key material still does not belong in the log.
    /// </summary>
    private void LogNewKeyDetail(string stan, IPaynetLink source, string control, string checkDigits,
        CryptographicServiceMessage? ksm, HsmProbeResult? probe, string rc, string? esm)
    {
        var keyType   = control.Length >= 2 ? control[..2] : "??";
        var direction = control.Length >= 4 ? control[2..4] : "??";

        var sb = new StringBuilder();

        sb.Append("  P-53   KeyType=").Append(keyType).Append(' ')
          .Append(keyType switch { "00" => "(PIN key / ZPK)", "01" => "(MAC key)", _ => "(unknown)" })
          .Append("  Direction=").Append(direction)
          .AppendLine(direction == "03" ? " (both incoming and outgoing)" : string.Empty);

        sb.Append("  S-120  CheckDigits=")
          .AppendLine(checkDigits.Length > 0 ? checkDigits : "(absent)");

        if (ksm is null)
            sb.AppendLine("  S-123  (absent, or unreadable — see the warning above)");
        else
            sb.Append("  S-123  MCL=").Append(ksm.MessageClass)
              .Append(" RCV=").Append(ksm.Receiver)
              .Append(" ORG=").Append(ksm.Originator)
              .Append(" KD=").Append(ksm.KeyData?.Length ?? 0).Append(" hex")
              .Append(ksm.KeyData?.Length == 32 ? " (3DES, wrapped under ZMK)" : string.Empty)
              .Append(" CTP=").AppendLine(ksm.CounterExpected ?? "(none)");

        sb.Append("  HSM    ").AppendLine(probe is null
            ? "not attempted — no KD/ to import"
            : $"A6 probe rc={probe.ResponseCode} ({probe.Description}) "
            + $"kcv={(probe.KeyCheckValue.Length > 0 ? probe.KeyCheckValue : "(none)")} "
            + $"matchesS120={probe.CheckDigitsMatch} — key discarded, not stored");

        sb.Append("  0810   RC=").Append(rc).Append("  S-123=").Append(esm ?? "(omitted)");

        _logger.LogInformation("[NET] New Key 0800 STAN={Stan} via {Link}{Nl}{Detail}",
            stan, source.Name, Environment.NewLine, sb.ToString());
    }

    private async Task Handle0820Async(Iso8583Message request, IPaynetLink source,
        IProducer<string, string> producer, CancellationToken ct)
    {
        var stan     = request.Get(11) ?? "000000";
        var infoCode = request.Get(70) ?? string.Empty;
        var mti      = request.Mti;

        if (!await _macService.VerifyInboundMacAsync(request, PaynetFieldSchema.Fields, ct))
            _logger.LogWarning("[NET] MAC verification failed for inbound {Mti} STAN={Stan}", mti, stan);

        if (infoCode == "201")
        {
            // Cutover SAF advice — respond 0830, do NOT dispose connection
            await HandleCutoverEventAsync(request, source, mti, stan, producer, ct);

            var advice0830 = new Iso8583Message { Mti = "0830" };
            advice0830.Set(7,  TransmissionDateTime());
            advice0830.Set(11, stan);
            advice0830.Set(39, "00");
            advice0830.Set(70, "201");
            await _macService.AppendMacAsync(advice0830, PaynetFieldSchema.Fields, ct);
            await source.SendAsync(Iso8583Builder.Build(advice0830, PaynetFieldSchema.Fields), ct);
            _logger.LogInformation("[NET] Cutover {Mti} STAN={Stan} → 0830 sent (SAF ack) via {Link}",
                mti, stan, source.Name);
            return;
        }

        // All other 0820/0821 = Logoff — respond 0830 + dispose
        var response = new Iso8583Message { Mti = "0830" };
        response.Set(7,  TransmissionDateTime());
        response.Set(11, stan);
        response.Set(39, "00");
        await _macService.AppendMacAsync(response, PaynetFieldSchema.Fields, ct);
        await source.SendAsync(Iso8583Builder.Build(response, PaynetFieldSchema.Fields), ct);
        _logger.LogInformation("[NET] Received {Mti} (Logoff) STAN={Stan} via {Link}, sent 0830",
            mti, stan, source.Name);
        await PublishEventAsync(producer, "LogoffReceived", stan, "00", ct);
        source.DisposeConnection();
    }

    private async Task Handle0500Async(Iso8583Message request, IPaynetLink source,
        IProducer<string, string> producer, CancellationToken ct)
    {
        var stan           = request.Get(11) ?? "000000";
        var settlementDate = request.Get(15) ?? string.Empty;

        if (!await _macService.VerifyInboundMacAsync(request, PaynetFieldSchema.Fields, ct))
            _logger.LogWarning("[NET] MAC verification failed for inbound 0500 STAN={Stan}", stan);

        var response = new Iso8583Message { Mti = "0510" };
        response.Set(7,  TransmissionDateTime());
        response.Set(11, stan);
        response.Set(39, "00");
        await _macService.AppendMacAsync(response, PaynetFieldSchema.Fields, ct);
        await source.SendAsync(Iso8583Builder.Build(response, PaynetFieldSchema.Fields), ct);

        var evt = new ReconciliationEvent(stan, settlementDate, "00", DateTime.UtcNow);
        await producer.ProduceAsync(
            KafkaTopics.ReconciliationEvents,
            new Message<string, string> { Key = stan, Value = JsonSerializer.Serialize(evt) },
            ct);

        await PublishEventAsync(producer, "ReconciliationAcknowledged", stan, "00", ct);
        _logger.LogInformation("[NET] Reconciliation 0500 STAN={Stan} SettlementDate={Date} → 0510 sent via {Link}",
            stan, settlementDate, source.Name);
    }

    private async Task HandleCutoverEventAsync(Iso8583Message request, IPaynetLink source, string mti, string stan,
        IProducer<string, string> producer, CancellationToken ct)
    {
        var settlementDate = request.Get(15) ?? string.Empty;
        var evt = new CutoverEvent(mti, stan, settlementDate, "00", DateTime.UtcNow);
        await producer.ProduceAsync(
            KafkaTopics.CutoverEvents,
            new Message<string, string> { Key = stan, Value = JsonSerializer.Serialize(evt) },
            ct);
        await PublishEventAsync(producer, "CutoverAcknowledged", stan, "00", ct);
        _logger.LogInformation("[NET] Cutover {Mti} STAN={Stan} SettlementDate={Date}", mti, stan, settlementDate);
    }

    // --- Participant-initiated sign-on ---

    /// <summary>
    /// Sends a participant-initiated Logon (0800 S-70=001) on <paramref name="link"/> and waits for
    /// the 0810. Invoked once per client TCP session by the link's Connected hook; returning false
    /// tears the connection down so the dial loop redials and signs on again.
    ///
    /// Uses SendHandshakeAsync, not SendAndWaitAsync — the latter waits for the logon to complete
    /// and would deadlock on its own result.
    /// </summary>
    public async Task<bool> SendLogonAsync(IPaynetLink link, IProducer<string, string> producer, CancellationToken ct)
    {
        var stan = await _stanService.NextAsync(ct);

        var logon = new Iso8583Message { Mti = "0800" };
        logon.Set(7,  TransmissionDateTime());
        logon.Set(11, stan);
        logon.Set(70, "001");

        // P-48 belongs on the logon and nowhere else: spec 4.3.2 conditions it on S-70="001", so
        // the echo (301), New Key (162) and cutover (201) messages must not carry it.
        if (!string.IsNullOrEmpty(_logonAdditionalData))
            logon.Set(48, _logonAdditionalData);

        _logger.LogInformation("[NET] Sending logon 0800 S-70=001 STAN={Stan} via {Link}", stan, link.Name);

        try
        {
            await _macService.AppendMacAsync(logon, PaynetFieldSchema.Fields, ct);
            var bytes = Iso8583Builder.Build(logon, PaynetFieldSchema.Fields);

            LogFrame("Logon", outbound: true, stan, link, bytes);

            var responseBytes = await link.SendHandshakeAsync(bytes, ct);

            // The handshake response bypasses the read loop's unsolicited path, so this is the only
            // place it can be dumped — without it a 0810 that fails to parse is invisible.
            LogFrame("Logon", outbound: false, stan, link, responseBytes);

            var iso0810 = Iso8583Parser.Parse(responseBytes, PaynetFieldSchema.Fields);
            var rc = iso0810.Get(39) ?? "??";

            if (!await _macService.VerifyInboundMacAsync(iso0810, PaynetFieldSchema.Fields, ct))
                _logger.LogWarning("[NET] MAC verification failed for inbound 0810 logon STAN={Stan}", stan);

            if (rc == "00")
            {
                _logger.LogInformation("[NET] Logon acknowledged STAN={Stan} RC={RC} via {Link}", stan, rc, link.Name);
                await PublishEventAsync(producer, "LogonAcknowledged", stan, rc, ct);
                return true;
            }

            // MTI and S-70 are logged alongside RC because RC="??" means DE39 was absent — that is a
            // malformed or unexpected reply, not a decline, and the two need telling apart.
            _logger.LogWarning("[NET] Logon rejected STAN={Stan} MTI={Mti} S70={Code} RC={RC} via {Link}",
                stan, iso0810.Mti, iso0810.Get(70) ?? "(none)", rc, link.Name);
            await PublishEventAsync(producer, "LogonFailed", stan, rc, ct);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false; // shutdown — don't publish
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("[NET] Logon timed out STAN={Stan} via {Link}", stan, link.Name);
            await PublishEventAsync(producer, "LogonFailed", stan, null, ct);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[NET] Logon failed STAN={Stan} via {Link}", stan, link.Name);
            await PublishEventAsync(producer, "LogonFailed", stan, null, ct);
            return false;
        }
    }

    // --- Participant-initiated echo loop ---

    public async Task RunEchoLoopAsync(IProducer<string, string> producer, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_echoIntervalSeconds), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!_link.IsReady) continue; // no automatic echo until the outbound link is signed on

            // SendEchoAsync can throw (e.g. HSM M6 GenerateMAC rc!=00) — this loop is started once,
            // fire-and-forget, for the gateway's whole lifetime, so an uncaught exception here would
            // silently kill all future echoes with no restart. Catch and retry next interval instead,
            // matching RunReconnectLoopAsync's post-reconnect echo call below.
            try
            {
                await SendEchoAsync(producer, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[NET] Periodic echo failed — will retry in {Secs}s", _echoIntervalSeconds);
            }
        }
    }

    public async Task RunReconnectLoopAsync(IProducer<string, string> producer, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_reconnectIntervalSeconds), ct);
            }
            catch (OperationCanceledException) { break; }

            if (_link.IsConnected) continue;

            // Publish TcpDisconnected once on state transition connected → disconnected
            if (_wasConnected)
            {
                _wasConnected = false;
                _logger.LogWarning("[NET] TCP disconnected — publishing TcpDisconnected event");
                await PublishEventAsync(producer, "TcpDisconnected", "000000", null, ct);
            }

            _logger.LogInformation("[NET] TCP disconnected — attempting reconnect to PayNet...");
            try
            {
                await _link.ConnectAsync(ct);
                _logger.LogInformation("[NET] Reconnected — waiting {Secs}s for PayNet Logon (0800 S-70=001)",
                    _logonWaitSeconds);

                // Give PayNet time to send the unsolicited 0800 S-70=001 Logon.
                // UnsolicitedMessageReceived handles it automatically.
                if (_logonWaitSeconds > 0)
                    await Task.Delay(TimeSpan.FromSeconds(_logonWaitSeconds), ct);

                if (_link.IsReady)
                {
                    _wasConnected = true;
                    await PublishEventAsync(producer, "TcpReconnected", "000000", "00", ct);
                    _logger.LogInformation("[NET] Sending post-reconnect echo to verify connection");
                    await SendEchoAsync(producer, ct);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[NET] Reconnect attempt failed — will retry in {Secs}s",
                    _reconnectIntervalSeconds);
            }
        }
    }

    private async Task SendEchoAsync(IProducer<string, string> producer, CancellationToken ct)
    {
        var stan = await _stanService.NextAsync(ct);

        var echo = new Iso8583Message { Mti = "0800" };
        echo.Set(7,  TransmissionDateTime());
        echo.Set(11, stan);
        echo.Set(70, "301");

        await _macService.AppendMacAsync(echo, PaynetFieldSchema.Fields, ct);
        var bytes = Iso8583Builder.Build(echo, PaynetFieldSchema.Fields);

        LogFrame("Echo", outbound: true, stan, _link, bytes);
        try
        {
            var responseBytes = await _link.SendAndWaitAsync(bytes, ct);

            // The echo is the only network-management exchange we still originate, so this is the
            // one place PayNet's own 0810 can be dumped field by field.
            LogFrame("Echo", outbound: false, stan, _link, responseBytes);

            var iso0810 = Iso8583Parser.Parse(responseBytes, PaynetFieldSchema.Fields);
            var rc = iso0810.Get(39) ?? "??";

            if (!await _macService.VerifyInboundMacAsync(iso0810, PaynetFieldSchema.Fields, ct))
                _logger.LogWarning("[NET] MAC verification failed for inbound 0810 echo STAN={Stan}", stan);

            _logger.LogInformation("[NET] Echo 0810 received STAN={Stan} RC={RC}", stan, rc);
            await PublishEventAsync(producer, "EchoSuccess", stan, rc, ct);
        }
        catch (OperationCanceledException)
        {
            // Shutdown — don't publish, just exit
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("[NET] Echo timed out STAN={Stan}", stan);
            await PublishEventAsync(producer, "EchoTimeout", stan, null, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[NET] Echo failed STAN={Stan}", stan);
            await PublishEventAsync(producer, "EchoTimeout", stan, null, ct);
        }
    }

    // --- Helpers ---

    /// <summary>
    /// DE7 Transmission Date and Time. Spec P-7: "The timestamp must be in Malaysia time
    /// (i.e. GMT + 8)" — stamping it in UTC makes every message look eight hours old to PayNet.
    /// </summary>
    private string TransmissionDateTime() =>
        DateTime.UtcNow.AddHours(_timeZoneOffsetHours).ToString("MMddHHmmss");

    /// <summary>
    /// Dumps one side of the sign-on exchange. The byte count is always logged — it is never
    /// sensitive, and it separates a truncated or empty reply from a well-formed one; the field
    /// table and the ASCII/hex bodies follow the existing LogNetworkManagementHex gate.
    /// </summary>
    private void LogFrame(string label, bool outbound, string stan, IPaynetLink link, byte[] frame)
    {
        var direction = outbound ? "request" : "response";

        if (!_logNetworkManagementHex)
        {
            _logger.LogInformation("[NET] {Label} {Direction} STAN={Stan} via {Link} — {Len} bytes",
                label, direction, stan, link.Name, frame.Length);
            return;
        }

        // On send the header is not in these bytes yet, but it is derived from the MTI, so the exact
        // characters the link is about to prepend can be shown. On a received frame the read loop
        // has already stripped PayNet's real header, so deriving one here would print bytes PayNet
        // never sent and pass them off as observed.
        var header = outbound ? PayNetHeader.ForMessage(frame).ToString() : null;

        _logger.LogInformation("[NET] {Label} {Direction} STAN={Stan} via {Link} — {Len} bytes{Nl}{Detail}",
            label, direction, stan, link.Name, frame.Length, Environment.NewLine,
            IsoText.Describe(frame, header));
    }

    private async Task PublishEventAsync(
        IProducer<string, string> producer,
        string eventType,
        string stan,
        string? responseCode,
        CancellationToken ct)
    {
        try
        {
            var evt = new NetworkManagementEvent(eventType, stan, responseCode, DateTime.UtcNow);
            await producer.ProduceAsync(
                KafkaTopics.NetworkEvents,
                new Message<string, string>
                {
                    Key   = stan,
                    Value = JsonSerializer.Serialize(evt)
                },
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[NET] Failed to publish {EventType} network event", eventType);
        }
    }
}
