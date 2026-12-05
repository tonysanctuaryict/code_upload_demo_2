namespace MyDebit.Contracts.Events;

public record NetworkManagementEvent(
    string EventType,      // "EchoSuccess", "EchoTimeout", "LogonAcknowledged", "LogoffReceived"
    string Stan,           // STAN from the 0800/0820
    string? ResponseCode,  // DE39 from 0810/0830; null on timeout
    DateTime OccurredUtc
);
