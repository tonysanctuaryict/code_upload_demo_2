namespace MyDebit.Contracts.Events;

/// <summary>
/// Published when PayNet sends 0800/0820/0821 Cutover (S-70=201).
/// MessageType distinguishes original 0800 from SAF 0820/0821 advice.
/// </summary>
public record CutoverEvent(
    string MessageType,     // "0800", "0820", or "0821"
    string Stan,
    string SettlementDate,  // MMDD from DE 15
    string ResponseCode,    // "00" = accepted
    DateTime OccurredUtc
);
