using Microsoft.Extensions.Logging;
using MyDebit.PaynetIso8583;

namespace MyDebit.PaynetGateway.Services;

public sealed class MacService : IMacService
{
    private readonly IHsmService _hsm;
    private readonly ILogger<MacService> _logger;

    public MacService(IHsmService hsm, ILogger<MacService> logger)
    {
        _hsm    = hsm;
        _logger = logger;
    }

    public string BuildMacDataBuffer(Iso8583Message message, IReadOnlyDictionary<int, Iso8583FieldDef> schema)
        => MacComputer.BuildDataBuffer(message, schema);

    public async Task AppendMacAsync(Iso8583Message message, IReadOnlyDictionary<int, Iso8583FieldDef> schema, CancellationToken ct = default)
    {
        var buffer = MacComputer.BuildDataBuffer(message, schema);
        var mac    = await _hsm.GenerateMacAsync(buffer, ct);

        if (mac is null)
        {
            _logger.LogInformation("[MAC] No key loaded yet — sending {Mti} without a MAC", message.Mti);
            return;
        }

        // Use S-128 when any secondary DE (65-127) is present; else P-64
        bool useSecondary = message.Fields.Keys.Any(k => k >= 65 && k != 128);
        if (useSecondary)
            message.Set(128, mac);
        else
            message.Set(64, mac);
    }

    public async Task<bool> VerifyInboundMacAsync(Iso8583Message message, IReadOnlyDictionary<int, Iso8583FieldDef> schema, CancellationToken ct = default)
    {
        // S-128 takes precedence; fall back to P-64
        var receivedMac = message.Get(128) ?? message.Get(64);
        if (receivedMac is null)
        {
            _logger.LogDebug("[MAC] No MAC field in inbound {Mti} — skipping verification", message.Mti);
            return true;
        }

        var buffer = MacComputer.BuildDataBuffer(message, schema);
        return await _hsm.VerifyMacAsync(buffer, receivedMac, ct);
    }
}
