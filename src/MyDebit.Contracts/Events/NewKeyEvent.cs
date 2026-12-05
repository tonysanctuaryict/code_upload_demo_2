namespace MyDebit.Contracts.Events;

/// <summary>
/// Published by MyDebit.PaynetGateway after successfully loading a New Key (0800, S-70=162) into the HSM.
/// Raw TR-31 key block is intentionally absent — PCI-DSS prohibits storing key material outside the HSM.
/// </summary>
public record NewKeyEvent(
    string Stan,
    string KeyUsage,      // 2-char from TR-31 header positions 5–6: "P0"=PIN, "M1"=MAC
    string CheckDigits,   // 6-char from S-120 (verification value, not key material)
    string KeyCheckValue, // KCV returned by HSM after successful load
    string HsmStatus,     // "loaded" or "failed"
    DateTime OccurredUtc
);
