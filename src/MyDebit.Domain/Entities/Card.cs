namespace MyDebit.Domain.Entities;

/// <summary>
/// Stores only masked/hashed card data — never PAN, CVV, or raw expiry.
/// </summary>
public class Card
{
    public long Id { get; set; }
    public string PanHash { get; set; } = string.Empty;   // SHA-256 of PAN
    public string MaskedPan { get; set; } = string.Empty; // e.g. 458123******7890
    public string CardBin { get; set; } = string.Empty;   // first 6 digits
    public string CardLast4 { get; set; } = string.Empty; // last 4 digits
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOn { get; set; }
}
