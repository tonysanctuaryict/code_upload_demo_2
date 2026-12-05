namespace MyDebit.PaynetGateway.Services;

/// <summary>Result returned by the HSM after a TR-31 key load command.</summary>
public record HsmLoadResult(bool Success, string KeyCheckValue);

/// <summary>
/// Outcome of a diagnostic key-import attempt. <paramref name="ResponseCode"/> is the HSM's rc
/// ("--" when no command reached it) and <paramref name="Description"/> the manual's text for it.
/// </summary>
public record HsmProbeResult(string ResponseCode, string Description, string KeyCheckValue,
    bool CheckDigitsMatch);

public interface IHsmService
{
    /// <summary>
    /// Sends a TR-31 key block to the HSM for secure loading.
    /// The key block must NEVER be persisted — it is passed directly to the HSM in memory only.
    /// Returns the Key Check Value (KCV) produced by the HSM for audit storage.
    /// </summary>
    Task<HsmLoadResult> LoadKeyAsync(string tr31KeyBlock, string checkDigits, CancellationToken ct = default);

    /// <summary>
    /// Diagnostic only. Attempts an A6 import of a key that arrived encrypted under the ZMK rather
    /// than in a TR-31 key block — PayNet's S-123 KD/ value — and reports what the HSM said.
    /// The imported key is DISCARDED: nothing is written to memory or Redis, so the single working
    /// key slot cannot be displaced by a PIN key arriving 0.3s before a MAC key. This exists to
    /// establish the right A6 encoding before those slots are split.
    /// </summary>
    /// <param name="keyUnderZmk">The bare key from the CSM's KD/ field, 32 hex for 3DES.</param>
    /// <param name="p53KeyType">P-53 KeyType: "00" = PIN key (ZPK), "01" = MAC key.</param>
    /// <param name="expectedCheckDigits">S-120 check digits, for comparison against the HSM's KCV.</param>
    Task<HsmProbeResult> ProbeZmkKeyImportAsync(string keyUnderZmk, string p53KeyType,
        string expectedCheckDigits, CancellationToken ct = default);

    /// <summary>
    /// Generates a 16-hex-char MAC for the given data buffer using the loaded TAK key (HSM M6 command).
    /// Returns null if no key has been loaded yet (before the first successful New Key exchange).
    /// </summary>
    Task<string?> GenerateMacAsync(string macDataBuffer, CancellationToken ct = default);

    /// <summary>
    /// Verifies a received MAC against the data buffer using the loaded TAK key (HSM M8 command).
    /// Returns true if the MAC is valid.
    /// </summary>
    Task<bool> VerifyMacAsync(string macDataBuffer, string receivedMac, CancellationToken ct = default);

    /// <summary>
    /// Deletes the persisted key reference (in-memory + Redis) so the gateway starts keyless
    /// and cleanly imports the next New Key (0800 S-70=162). Used when switching KEK/ZMK
    /// (Hsm:ClearKeyOnStartup) — the old working key was wrapped for a different peer.
    /// </summary>
    Task ClearPersistedKeyAsync(CancellationToken ct = default);

    /// <summary>
    /// Raised when the HSM connection transitions up/down (edge-triggered — fires once per
    /// transition, not on every failed command). true = connection restored, false = connection
    /// lost. Decouples IHsmService from Kafka/messaging — the composition root wires the actual
    /// publish.
    /// </summary>
    Func<bool, Task>? ConnectionStateChanged { get; set; }
}
