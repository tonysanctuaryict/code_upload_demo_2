using Microsoft.Extensions.Logging;
using MyDebit.PaynetIso8583;

namespace MyDebit.PaynetGateway.Services;

/// <summary>
/// Dev/test HSM stub. Uses software 3DES-CBC MAC (MacComputer) with a fixed test TAK key.
/// Both gateway and PaynetHostSimulator use the same key, enabling end-to-end MAC roundtrip in dev.
/// Replace with PayshieldHsmService for production — see documents/mydebit-flow/mac-implementation-plan.md.
/// </summary>
public sealed class StubHsmService : IHsmService
{
    // Dev test TAK key (16 bytes). Same value in TcpSimulatorWorker for end-to-end roundtrip.
    private static readonly byte[] _testTakKey = Convert.FromHexString("0123456789ABCDEFFEDCBA9876543210");

    private readonly ILogger<StubHsmService> _logger;

    public StubHsmService(ILogger<StubHsmService> logger) => _logger = logger;

    public Task<HsmLoadResult> LoadKeyAsync(string tr31KeyBlock, string checkDigits, CancellationToken ct = default)
    {
        var keyUsage = tr31KeyBlock.Length >= 7 ? tr31KeyBlock[5..7] : "??";
        _logger.LogInformation("[HSM] STUB: LoadKey KeyUsage={Usage} CheckDigits={Digits}",
            keyUsage, checkDigits);
        return Task.FromResult(new HsmLoadResult(true, "STUB00"));
    }

    public Task<HsmProbeResult> ProbeZmkKeyImportAsync(string keyUnderZmk, string p53KeyType,
        string expectedCheckDigits, CancellationToken ct = default)
    {
        // The stub holds a fixed test key and speaks no host commands, so there is no rc to report.
        _logger.LogInformation("[HSM] STUB: ZMK key import probe KeyType={KeyType} KdLen={Len}",
            p53KeyType, keyUnderZmk.Length);
        return Task.FromResult(new HsmProbeResult("--", "stub HSM — no host command sent", "", false));
    }

    public Task<string?> GenerateMacAsync(string macDataBuffer, CancellationToken ct = default)
    {
        var mac = MacComputer.Compute(macDataBuffer, _testTakKey);
        _logger.LogInformation("[HSM] STUB: GenerateMAC bufferLen={Len} mac={Mac}", macDataBuffer.Length, mac);
        return Task.FromResult<string?>(mac);
    }

    public Task<bool> VerifyMacAsync(string macDataBuffer, string receivedMac, CancellationToken ct = default)
    {
        var valid = MacComputer.Verify(macDataBuffer, _testTakKey, receivedMac);
        _logger.LogInformation("[HSM] STUB: VerifyMAC receivedMac={Mac} valid={Valid}", receivedMac, valid);
        return Task.FromResult(valid);
    }

    public Task ClearPersistedKeyAsync(CancellationToken ct = default)
    {
        // Stub holds a fixed test key — nothing persisted to clear.
        return Task.CompletedTask;
    }

    // Stub never touches the network, so its "connection" never goes down — no-op.
    public Func<bool, Task>? ConnectionStateChanged { get; set; }
}
