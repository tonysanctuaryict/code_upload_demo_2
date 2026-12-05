namespace MyDebit.Contracts.Events;

/// <summary>Published when PayNet sends a 0500 Reconciliation request (RC="00" = accepted).</summary>
public record ReconciliationEvent(
    string Stan,
    string SettlementDate,  // MMDD from DE 15
    string ResponseCode,    // "00" = accepted
    DateTime OccurredUtc
);
