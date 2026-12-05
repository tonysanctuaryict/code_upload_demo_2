namespace MyDebit.PaynetIso8583;

/// <summary>
/// Immutable definition for a single ISO 8583 data element.
/// </summary>
/// <param name="Id">Data element number (e.g. 2 for PAN).</param>
/// <param name="Name">Human-readable field name for logging.</param>
/// <param name="Type">Fixed or variable-length type.</param>
/// <param name="MaxLength">Maximum length in characters.</param>
/// <param name="Format">Numeric or alphanumeric padding convention.</param>
public record Iso8583FieldDef(int Id, string Name, FieldType Type, int MaxLength, FieldFormat Format);
