namespace MyDebit.PaynetIso8583;

/// <summary>
/// ANSI X9.17 Cryptographic Service Message — the payload of ISO data element S-123, which carries
/// PayNet's dynamic key management data whenever TR-31 Key Block (S-110) is not in use.
///
/// Wire form is <c>CSM(</c>, then every present field as a 2–3 character identifier, <c>/</c>, its
/// value and a single blank terminator, then <c>)</c>. PayNet supports three classes: KSM carries a
/// new key, RSM acknowledges it, ESM rejects it and names the reason in ERF. ERF values are
/// C = cannot process, F = format error, H = invalid receiver/originator id, P = counter mismatch.
///
/// See documents/wiki/06-network-message-flows.md §6.2 for the field table and class list, and
/// documents/wiki/05-data-elements.md for S-123 itself.
/// </summary>
/// <param name="MessageClass">MCL — KSM, RSM or ESM.</param>
/// <param name="Receiver">RCV — the FIID this message is addressed to.</param>
/// <param name="Originator">ORG — the FIID that sent it.</param>
/// <param name="KeyData">KD — the new key, 32 hex characters for 3DES or 16 for DES (KSM only).</param>
/// <param name="CounterExpected">CTP — key counter expected by the KSM receiver.</param>
/// <param name="CounterReceived">CTR — counter originally sent by the KSM originator (ESM only).</param>
/// <param name="ErrorCode">ERF — rejection reason (ESM only).</param>
public sealed record CryptographicServiceMessage(
    string MessageClass,
    string Receiver,
    string Originator,
    string? KeyData = null,
    string? CounterExpected = null,
    string? CounterReceived = null,
    string? ErrorCode = null)
{
    /// <summary>ERF value for an ESM: the message was understood but could not be processed.</summary>
    public const string ErrorCannotProcess = "C";

    /// <summary>ERF value for an ESM: the message could not be read.</summary>
    public const string ErrorFormat = "F";

    /// <summary>
    /// Reads a CSM off the wire. MCL, RCV and ORG appear in every class PayNet supports, so their
    /// absence is a format error rather than a null field.
    /// </summary>
    /// <exception cref="FormatException">The value is not a well-formed CSM.</exception>
    public static CryptographicServiceMessage Parse(string csm)
    {
        if (string.IsNullOrEmpty(csm)
            || !csm.StartsWith("CSM(", StringComparison.Ordinal)
            || !csm.EndsWith(")", StringComparison.Ordinal))
            throw new FormatException($"S-123 is not a CSM: '{csm}'");

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in csm[4..^1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var slash = token.IndexOf('/');
            if (slash <= 0)
                throw new FormatException($"CSM field '{token}' is not in ID/VALUE form: '{csm}'");
            fields[token[..slash]] = token[(slash + 1)..];
        }

        return new CryptographicServiceMessage(
            Required("MCL"),
            Required("RCV"),
            Required("ORG"),
            fields.GetValueOrDefault("KD"),
            fields.GetValueOrDefault("CTP"),
            fields.GetValueOrDefault("CTR"),
            fields.GetValueOrDefault("ERF"));

        string Required(string id) => fields.TryGetValue(id, out var value)
            ? value
            : throw new FormatException($"CSM is missing the mandatory '{id}' field: '{csm}'");
    }

    /// <summary>
    /// Renders the CSM for S-123. Fields are emitted in the order the spec tabulates them and
    /// absent ones are skipped, which is what distinguishes the classes from each other.
    /// </summary>
    public string Format()
    {
        var sb = new System.Text.StringBuilder("CSM(");

        Append("MCL", MessageClass);
        Append("RCV", Receiver);
        Append("ORG", Originator);
        Append("KD",  KeyData);
        Append("CTP", CounterExpected);
        Append("CTR", CounterReceived);
        Append("ERF", ErrorCode);

        return sb.Append(')').ToString();

        void Append(string id, string? value)
        {
            if (!string.IsNullOrEmpty(value))
                sb.Append(id).Append('/').Append(value).Append(' ');
        }
    }
}
