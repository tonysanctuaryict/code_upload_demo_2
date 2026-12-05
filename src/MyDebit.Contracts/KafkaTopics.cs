namespace MyDebit.Contracts;

/// <summary>
/// Kafka topic name constants.
/// </summary>
public static class KafkaTopics
{
    public const string TxnRequest      = "txn.request";
    public const string IsoRequest      = "iso.request";
    public const string IsoResponse     = "iso.response";
    public const string TxnCompleted    = "txn.completed";
    public const string TxnReversal     = "txn.reversal";
    public const string AuditEvents     = "audit.events";

    /// <summary>
    /// Consumed exclusively by MyDebit.PaynetGateway.
    /// Contains AES-encrypted PAN and Expiry for real TCP ISO 8583 transmission.
    /// </summary>
    public const string PaynetIsoRequest = "paynet.iso.request";

    /// <summary>
    /// Published by MyDebit.PaynetGateway after a New Key (S-70=162) is loaded into the HSM.
    /// Consumed by MyDebit.Worker to persist key metadata (KCV, usage, status) to the database.
    /// Raw TR-31 key block is never published — PCI-DSS requires key material stays in the HSM.
    /// </summary>
    public const string KeyManagement = "key.management";

    /// <summary>All network management lifecycle events — logon, echo, cutover, reconciliation.
    /// Replaces publishing these to audit.events (which carries transaction audit events only).</summary>
    public const string NetworkEvents = "network.events";

    /// <summary>Published by MyDebit.PaynetGateway when PayNet sends 0800/0820/0821 Cutover (S-70=201).
    /// Consumed by MyDebit.Worker to persist to the cutovers table.</summary>
    public const string CutoverEvents = "cutover.events";

    /// <summary>Published by MyDebit.PaynetGateway when PayNet sends a 0500 Reconciliation request.
    /// Consumed by MyDebit.Worker to persist to the reconciliations table.</summary>
    public const string ReconciliationEvents = "reconciliation.events";
}
