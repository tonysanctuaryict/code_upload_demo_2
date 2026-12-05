using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MyDebit.Contracts;
using MyDebit.Contracts.Events;
using MyDebit.PaynetGateway.Handlers;
using MyDebit.PaynetGateway.Mapping;
using MyDebit.PaynetGateway.Options;
using MyDebit.PaynetGateway.Services;
using MyDebit.PaynetGateway.Tcp;
using MyDebit.PaynetIso8583;

namespace MyDebit.PaynetGateway.Workers;

/// <summary>
/// Consumes iso.request → dispatches by MTI:
///   0200: decrypts PAN/Expiry → builds binary ISO 0200 → TCP → parses 0210 → publishes iso.response
///   0400: builds binary ISO 0400 (no PAN) → TCP → parses 0410 → publishes iso.response
///
/// Also handles network management flows via NetworkManagementHandler:
///   - Reconnect loop                  (proactive TCP reconnect + post-reconnect echo)
///   - Sign-on on the client link      (0800 S-70=001 out → 0810 in, once per TCP session)
///   - Logon/Echo Initiated By PayNet  (0800 in → 0810 out)
///   - Logoff Initiated By PayNet      (0820 in → 0830 out)
///   - Echo Initiated By Participant   (periodic 0800 out → 0810 in)
///
/// When the outbound link is not ready, Kafka consumption is paused (Layer 1 guard) and any message that
/// fails mid-processing is held in a pending slot without committing its offset (Layer 2).
/// On TCP reconnect, the held message is retried automatically.
///
/// Non-TCP failures (decryption, mapping, parse) publish RC=96 and commit the offset.
/// </summary>
public class PaynetGatewayWorker : BackgroundService
{
    private readonly PaynetGatewayOptions _options;
    private readonly IFieldDecryptionService _decryption;
    private readonly IsoPayloadMapper _mapper;
    private readonly IsoResponseMapper _responseMapper;
    private readonly IPaynetLink _tcpClient;
    private readonly NetworkManagementHandler _networkMgmt;
    private readonly IMacService _macService;
    private readonly IHsmService _hsmService;
    private readonly ILogger<PaynetGatewayWorker> _logger;

    public PaynetGatewayWorker(
        IOptions<PaynetGatewayOptions> options,
        IFieldDecryptionService decryption,
        IsoPayloadMapper mapper,
        IsoResponseMapper responseMapper,
        IPaynetLink tcpClient,
        NetworkManagementHandler networkMgmt,
        IMacService macService,
        IHsmService hsmService,
        ILogger<PaynetGatewayWorker> logger)
    {
        _options        = options.Value;
        _decryption     = decryption;
        _mapper         = mapper;
        _responseMapper = responseMapper;
        _tcpClient      = tcpClient;
        _networkMgmt    = networkMgmt;
        _macService     = macService;
        _hsmService     = hsmService;
        _logger         = logger;
    }

    protected virtual IConsumer<string, string> CreateConsumer(ConsumerConfig config) =>
        new ConsumerBuilder<string, string>(config).Build();

    protected virtual IProducer<string, string> CreateProducer(ProducerConfig config) =>
        new ProducerBuilder<string, string>(config).Build();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = _options.BootstrapServers,
            GroupId          = _options.ConsumerGroupId,
            AutoOffsetReset  = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        var producerConfig = new ProducerConfig
        {
            BootstrapServers = _options.BootstrapServers,
            Acks             = Acks.All
        };

        using var consumer = CreateConsumer(consumerConfig);
        using var producer = CreateProducer(producerConfig);

        // Wire unsolicited handler so the TCP read loop can respond to PayNet-initiated 0800/0820.
        // The link the message arrived on is passed through so the reply goes back out on it —
        // the inbound listener and the outbound client link both run at the same time.
        _tcpClient.UnsolicitedMessageReceived =
            (msg, link) => _networkMgmt.HandleAsync(msg, link, producer, stoppingToken);

        // Sign-on hook: the client link fires this after each successful connect and stays
        // not-ready until it returns true.
        _tcpClient.Connected =
            link => _networkMgmt.SendLogonAsync(link, producer, stoppingToken);

        // Publish an operational event whenever the HSM connection transitions up/down, so
        // network.events (already consumed by NetworkEventConsumerWorker/MonitorEventConsumerWorker
        // in MyDebit.Worker) can alert on HSM outages — mirrors the existing TcpDisconnected/
        // TcpReconnected pattern used for the PayNet TCP link below.
        _hsmService.ConnectionStateChanged = async connected =>
        {
            var eventType = connected ? "HsmReconnected" : "HsmDisconnected";
            try
            {
                var evt = new NetworkManagementEvent(eventType, "000000", null, DateTime.UtcNow);
                await producer.ProduceAsync(
                    KafkaTopics.NetworkEvents,
                    new Message<string, string> { Key = "000000", Value = JsonSerializer.Serialize(evt) },
                    stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[GW] Failed to publish {EventType} network event", eventType);
            }
        };

        // Start the links now that both callbacks are wired, so the listener binds and the client
        // starts dialing at startup rather than on the first reconnect tick.
        await _tcpClient.ConnectAsync(stoppingToken);

        consumer.Subscribe(KafkaTopics.IsoRequest);
        _logger.LogInformation("PaynetGatewayWorker started, listening on topic '{Topic}'",
            KafkaTopics.IsoRequest);

        // Start proactive reconnect loop and periodic echo in the background (fire-and-forget).
        if (_options.ReconnectIntervalSeconds > 0)
            _ = _networkMgmt.RunReconnectLoopAsync(producer, stoppingToken);

        if (_options.EchoIntervalSeconds > 0)
            _ = _networkMgmt.RunEchoLoopAsync(producer, stoppingToken);

        ConsumeResult<string, string>? pending = null;
        bool wasPaused = false;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Layer 1: gate — don't pull new messages (or retry pending) until the outbound
                // link is connected AND signed on
                if (!_tcpClient.IsReady)
                {
                    if (!wasPaused)
                    {
                        _logger.LogWarning("[GW] PayNet link not ready — pausing Kafka consumption");
                        wasPaused = true;
                    }
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                    continue;
                }

                if (wasPaused)
                {
                    _logger.LogInformation("[GW] PayNet link ready — resuming Kafka consumption");
                    wasPaused = false;
                }

                var consumeResult = pending ?? consumer.Consume(stoppingToken);
                pending = null;

                if (consumeResult?.Message is null) continue;

                IsoRequestEvent? evt;
                try
                {
                    evt = JsonSerializer.Deserialize<IsoRequestEvent>(consumeResult.Message.Value);
                }
                catch (JsonException jex)
                {
                    _logger.LogError(jex, "[GW] Skipping undeserializable message at offset {Offset}",
                        consumeResult.Offset);
                    consumer.Commit(consumeResult);
                    continue;
                }

                if (evt is null)
                {
                    consumer.Commit(consumeResult);
                    continue;
                }

                // Dispatch by MTI — Layer 2 hold applies to all TCP-routed messages.
                var mti = evt.IsoPayload.Split('|')[0];
                bool commit = mti switch
                {
                    "0200" => await ProcessAsync(evt, producer, stoppingToken),
                    "0400" => await Process0400Async(evt, producer, stoppingToken),
                    _      => CommitUnknown(evt, mti)
                };
                if (commit)
                {
                    consumer.Commit(consumeResult);
                }
                else
                {
                    pending = consumeResult;
                    _logger.LogWarning("[GW] Holding STAN={Stan} UUID={UUID} — will retry when TCP reconnects",
                        evt.Stan, evt.TransactionUUID);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[GW] Unhandled error in PaynetGatewayWorker");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        consumer.Close();
        _logger.LogInformation("PaynetGatewayWorker stopped.");
    }

    // Returns true  → commit the Kafka offset (message fully processed or permanently failed).
    // Returns false → hold the message; do not commit, retry when TCP reconnects.
    private async Task<bool> ProcessAsync(
        IsoRequestEvent evt,
        IProducer<string, string> producer,
        CancellationToken ct)
    {
        _logger.LogInformation("[GW] Processing {UUID} STAN={Stan}", evt.TransactionUUID, evt.Stan);

        // 1. Decrypt PAN and Expiry
        if (string.IsNullOrEmpty(evt.EncryptedPan) || string.IsNullOrEmpty(evt.EncryptedExpiry))
        {
            _logger.LogError("[GW] Missing encrypted card data for {UUID}", evt.TransactionUUID);
            await PublishErrorAsync(producer, evt, "96", ct);
            return true;
        }

        string pan, expiry;
        try
        {
            pan    = _decryption.Decrypt(evt.EncryptedPan);
            expiry = _decryption.Decrypt(evt.EncryptedExpiry);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GW] Decryption failed for {UUID}", evt.TransactionUUID);
            await PublishErrorAsync(producer, evt, "96", ct);
            return true;
        }

        // Decrypt Track 2 data if merchant supplied it
        string? track2Data = null;
        if (!string.IsNullOrEmpty(evt.EncryptedTrack2Data))
        {
            try { track2Data = _decryption.Decrypt(evt.EncryptedTrack2Data); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[GW] Track2Data decryption failed for {UUID}, will construct from PAN/expiry", evt.TransactionUUID);
            }
        }

        // 2. Map to ISO 8583 0200
        Iso8583Message iso0200;
        try
        {
            iso0200 = _mapper.MapTo0200(evt, pan, expiry, track2Data, evt.MerchantNameLocation);
        }
        catch (FormatException fx)
        {
            _logger.LogError(fx, "[GW] IsoPayload mapping failed for {UUID}", evt.TransactionUUID);
            await PublishErrorAsync(producer, evt, "96", ct);
            return true;
        }

        // 3. Log fields if enabled (PAN always masked)
        if (_options.LogIsoFields)
            LogIsoFields(iso0200, evt.TransactionUUID);

        // 3a. Append MAC (S-125 always present → DE128)
        await _macService.AppendMacAsync(iso0200, PaynetFieldSchema.Fields, ct);

        // 4. Build binary ISO 8583 bytes
        var msgBytes = Iso8583Builder.Build(iso0200, PaynetFieldSchema.Fields);

        if (_options.LogIsoHex)
            LogIsoHexDump(msgBytes, iso0200, evt.TransactionUUID);

        // 5. Send over TCP and receive response
        byte[] responseBytes;
        try
        {
            responseBytes = await _tcpClient.SendAndWaitAsync(msgBytes, ct);
        }
        catch (Exception tcpEx)
        {
            _logger.LogWarning(tcpEx, "[GW] TCP failure for {UUID} STAN={Stan} — message will be held and retried",
                evt.TransactionUUID, evt.Stan);
            return false;
        }

        // 6. Parse 0210 response
        Iso8583Message iso0210;
        try
        {
            iso0210 = Iso8583Parser.Parse(responseBytes, PaynetFieldSchema.Fields);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GW] Failed to parse 0210 response for {UUID}", evt.TransactionUUID);
            await PublishErrorAsync(producer, evt, "96", ct);
            return true;
        }

        // 6a. Verify MAC on inbound 0210 (soft: log warning, continue)
        if (!await _macService.VerifyInboundMacAsync(iso0210, PaynetFieldSchema.Fields, ct))
            _logger.LogWarning("[GW] MAC verification failed on 0210 response for {UUID}", evt.TransactionUUID);

        // 7. Map to pipe-delimited payload and publish to iso.response
        var isoPayload = _responseMapper.MapToIsoPayload(iso0210);

        _logger.LogInformation("[GW] Response {Mti} RC={RC} Approval={Approval} for {UUID}",
            iso0210.Mti, iso0210.Get(39), iso0210.Get(38), evt.TransactionUUID);

        var isoResponse = new IsoResponseEvent(
            TransactionUUID: evt.TransactionUUID,
            Stan: evt.Stan,
            IsoPayload: isoPayload
        );

        await producer.ProduceAsync(
            KafkaTopics.IsoResponse,
            new Message<string, string>
            {
                Key   = evt.TransactionUUID,
                Value = JsonSerializer.Serialize(isoResponse)
            },
            ct);

        _logger.LogInformation("[GW] Published iso.response for {UUID}", evt.TransactionUUID);
        return true;
    }

    // Returns true  → commit the Kafka offset.
    // Returns false → hold the message; do not commit, retry when TCP reconnects.
    private async Task<bool> Process0400Async(
        IsoRequestEvent evt,
        IProducer<string, string> producer,
        CancellationToken ct)
    {
        _logger.LogInformation("[GW] Processing 0400 reversal {UUID} STAN={Stan}", evt.TransactionUUID, evt.Stan);

        Iso8583Message iso0400;
        try
        {
            iso0400 = _mapper.MapTo0400(evt);
        }
        catch (FormatException fx)
        {
            _logger.LogError(fx, "[GW] 0400 IsoPayload mapping failed for {UUID}", evt.TransactionUUID);
            await PublishErrorAsync(producer, evt, "96", ct, "0410");
            return true;
        }

        if (_options.LogIsoFields)
            LogIsoFields(iso0400, evt.TransactionUUID);

        await _macService.AppendMacAsync(iso0400, PaynetFieldSchema.Fields, ct);

        var msgBytes = Iso8583Builder.Build(iso0400, PaynetFieldSchema.Fields);

        if (_options.LogIsoHex)
            LogIsoHexDump(msgBytes, iso0400, evt.TransactionUUID);

        byte[] responseBytes;
        try
        {
            responseBytes = await _tcpClient.SendAndWaitAsync(msgBytes, ct);
        }
        catch (Exception tcpEx)
        {
            _logger.LogWarning(tcpEx,
                "[GW] TCP failure for 0400 {UUID} STAN={Stan} — message will be held and retried",
                evt.TransactionUUID, evt.Stan);
            return false;
        }

        Iso8583Message iso0410;
        try
        {
            iso0410 = Iso8583Parser.Parse(responseBytes, PaynetFieldSchema.Fields);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GW] Failed to parse 0410 response for {UUID}", evt.TransactionUUID);
            await PublishErrorAsync(producer, evt, "96", ct, "0410");
            return true;
        }

        if (!await _macService.VerifyInboundMacAsync(iso0410, PaynetFieldSchema.Fields, ct))
            _logger.LogWarning("[GW] MAC verification failed on 0410 response for {UUID}", evt.TransactionUUID);

        var isoPayload = _responseMapper.MapToIsoPayload(iso0410);

        _logger.LogInformation("[GW] 0410 response RC={RC} Approval={Approval} for {UUID}",
            iso0410.Get(39), iso0410.Get(38), evt.TransactionUUID);

        var isoResponse = new IsoResponseEvent(
            TransactionUUID: evt.TransactionUUID,
            Stan: evt.Stan,
            IsoPayload: isoPayload
        );

        await producer.ProduceAsync(
            KafkaTopics.IsoResponse,
            new Message<string, string>
            {
                Key   = evt.TransactionUUID,
                Value = JsonSerializer.Serialize(isoResponse)
            },
            ct);

        _logger.LogInformation("[GW] Published iso.response for 0410 {UUID}", evt.TransactionUUID);
        return true;
    }

    private bool CommitUnknown(IsoRequestEvent evt, string mti)
    {
        _logger.LogWarning("[GW] Unknown MTI={Mti} for {UUID} — skipping", mti, evt.TransactionUUID);
        return true;
    }

    private void LogIsoHexDump(byte[] msgBytes, Iso8583Message msg, string uuid)
    {
        // msgBytes = raw ISO body (no PayNet header, no length prefix) — header is added in TcpPaynetClient
        // Wire bytes sent = [2-byte length][12-byte PayNetHeader][msgBytes]
        // Same header the link will actually put on the wire, so the dump is not a fiction.
        var header = PayNetHeader.ForMessage(msgBytes);
        var fullWireBytes = header.Prepend(msgBytes);

        var sb = new StringBuilder();
        sb.AppendLine($"[GW] ISO 8583 hex dump for {uuid}:");

        sb.AppendLine($"  [HDR ] - [{header}]");

        var mti = Encoding.ASCII.GetString(msgBytes, 0, 4);
        sb.AppendLine($"  [0000] - [{mti}]");

        // Bitmaps are already 16 ASCII hex characters on the wire — read them, don't re-encode.
        var primaryHex = Encoding.ASCII.GetString(msgBytes, 4, 16);
        bool hasSecondary = (Convert.FromHexString(primaryHex)[0] & 0x80) != 0;
        sb.AppendLine($"  [0001] - [{primaryHex}] - primary bitmap");

        string secondaryHex = string.Empty;
        if (hasSecondary && msgBytes.Length >= 36)
        {
            secondaryHex = Encoding.ASCII.GetString(msgBytes, 20, 16);
            sb.AppendLine($"  [0001S] - [{secondaryHex}] - secondary bitmap");
        }

        // Each field in ascending DE order (DE2 PAN always masked)
        foreach (var (de, value) in msg.Fields.OrderBy(k => k.Key))
        {
            var display = de == 2 ? new string('*', value.Trim().Length) : value.Trim();
            sb.AppendLine($"  [{de:D4}] - [{display}]");
        }

        // Row A: re-parseable wire text — MTI + bitmapHex(es) + length-prefixed field values
        // LLVar→DD+value  LLLVar→DDD+value  Fixed→padded to MaxLength
        // Use this string to re-verify parsing with an external ISO 8583 tool.
        var sbA = new StringBuilder();
        sbA.Append(mti);
        sbA.Append(primaryHex);
        if (hasSecondary) sbA.Append(secondaryHex);

        foreach (var (de, value) in msg.Fields.OrderBy(k => k.Key))
        {
            var display = de == 2 ? new string('*', value.Trim().Length) : value.Trim();
            if (PaynetFieldSchema.Fields.TryGetValue(de, out var def))
            {
                switch (def.Type)
                {
                    case FieldType.Fixed:
                        var enc = def.Format == FieldFormat.Numeric
                            ? display.PadLeft(def.MaxLength, '0')
                            : display.PadRight(def.MaxLength, ' ');
                        sbA.Append(enc.Length > def.MaxLength ? enc[..def.MaxLength] : enc);
                        break;
                    case FieldType.LLVar:
                        sbA.Append(display.Length.ToString("D2"));
                        sbA.Append(display);
                        break;
                    case FieldType.LLLVar:
                        sbA.Append(display.Length.ToString("D3"));
                        sbA.Append(display);
                        break;
                    default:
                        sbA.Append(display);
                        break;
                }
            }
            else
            {
                sbA.Append(display);
            }
        }

        sb.AppendLine($"  [A      ] - [{sbA}]");
        sb.Append($"  [FULLHEX] - [{Convert.ToHexString(fullWireBytes)}]");

        _logger.LogInformation("{Dump}", sb.ToString());
    }

    private void LogIsoFields(Iso8583Message msg, string uuid)
    {
        var sb = new StringBuilder();
        foreach (var (de, value) in msg.Fields.OrderBy(k => k.Key))
        {
            var display = de == 2 ? "****" : value.Trim(); // always mask PAN (DE2)
            sb.Append($" DE{de:D2}={display}");
        }
        _logger.LogInformation("[GW] 0200 fields for {UUID}:{Fields}", uuid, sb.ToString());
    }

    private async Task PublishErrorAsync(
        IProducer<string, string> producer,
        IsoRequestEvent evt,
        string responseCode,
        CancellationToken ct,
        string responseMti = "0210")
    {
        var errorResponse = new IsoResponseEvent(
            TransactionUUID: evt.TransactionUUID,
            Stan: evt.Stan,
            IsoPayload: $"{responseMti}|{evt.Stan}|{responseCode}|"
        );

        await producer.ProduceAsync(
            KafkaTopics.IsoResponse,
            new Message<string, string>
            {
                Key   = evt.TransactionUUID,
                Value = JsonSerializer.Serialize(errorResponse)
            },
            ct);

        _logger.LogWarning("[GW] Published error iso.response RC={RC} for {UUID}",
            responseCode, evt.TransactionUUID);
    }
}
