namespace MyDebit.PaynetIso8583;

/// <summary>
/// Defines how the length of an ISO 8583 data element is expressed.
/// </summary>
public enum FieldType
{
    /// <summary>Fixed length — always exactly MaxLength bytes.</summary>
    Fixed,

    /// <summary>Variable length up to MaxLength, prefixed with a 2-digit decimal length indicator.</summary>
    LLVar,

    /// <summary>Variable length up to MaxLength, prefixed with a 3-digit decimal length indicator.</summary>
    LLLVar
}
