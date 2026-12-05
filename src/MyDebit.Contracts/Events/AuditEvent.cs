namespace MyDebit.Contracts.Events;

/// <summary>
/// Published to topic: audit.events
/// Written for every significant action in the system.
/// </summary>
public record AuditEvent(
    string Entity,
    string EntityId,
    string? TransactionUUID,
    string Action,
    string Data,            // JSON
    DateTime OccurredOn
);
