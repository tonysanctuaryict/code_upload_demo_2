namespace MyDebit.PaynetIso8583;

/// <summary>
/// Represents a single ISO 8583 message with an MTI and a dictionary of data elements.
/// Fields are keyed by DE number (e.g. 2 = PAN, 11 = STAN).
/// </summary>
public class Iso8583Message
{
    /// <summary>Message Type Indicator (e.g. "0200", "0210").</summary>
    public string Mti { get; set; } = string.Empty;

    /// <summary>Data elements keyed by DE number.</summary>
    public Dictionary<int, string> Fields { get; } = new();

    /// <summary>Set a data element value.</summary>
    public void Set(int de, string value) => Fields[de] = value;

    /// <summary>Get a data element value, or null if not present.</summary>
    public string? Get(int de) => Fields.TryGetValue(de, out var v) ? v : null;

    /// <summary>Returns true if the data element is present.</summary>
    public bool Has(int de) => Fields.ContainsKey(de);
}
