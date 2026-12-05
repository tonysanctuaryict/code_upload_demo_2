namespace MyDebit.PaynetIso8583;

/// <summary>
/// Defines the character set / padding convention for an ISO 8583 data element.
/// </summary>
public enum FieldFormat
{
    /// <summary>Digits only. Fixed fields are left-padded with '0'.</summary>
    Numeric,

    /// <summary>Printable characters. Fixed fields are right-padded with space.</summary>
    Alphanumeric
}
