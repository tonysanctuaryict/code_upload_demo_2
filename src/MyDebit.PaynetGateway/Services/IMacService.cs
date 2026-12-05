using MyDebit.PaynetIso8583;

namespace MyDebit.PaynetGateway.Services;

public interface IMacService
{
    /// <summary>Builds the MAC data buffer string from a message (MTI + all DEs except DE64/DE128, wire-encoded).</summary>
    string BuildMacDataBuffer(Iso8583Message message, IReadOnlyDictionary<int, Iso8583FieldDef> schema);

    /// <summary>
    /// Generates MAC via HSM and sets DE64 or S-128 on the message.
    /// Call before Iso8583Builder.Build when sending outbound messages.
    /// No-op for the MAC field if no key has been loaded yet — the message is still sent, unMAC'd.
    /// </summary>
    Task AppendMacAsync(Iso8583Message message, IReadOnlyDictionary<int, Iso8583FieldDef> schema, CancellationToken ct = default);

    /// <summary>
    /// Verifies the MAC in DE64 or S-128 of an inbound message via HSM.
    /// Returns true if MAC is valid or if no MAC field is present (soft verification).
    /// </summary>
    Task<bool> VerifyInboundMacAsync(Iso8583Message message, IReadOnlyDictionary<int, Iso8583FieldDef> schema, CancellationToken ct = default);
}
