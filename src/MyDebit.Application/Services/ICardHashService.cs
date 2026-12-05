namespace MyDebit.Application.Services;

public interface ICardHashService
{
    /// <summary>SHA-256 hash of the PAN — used as lookup key, never the raw PAN.</summary>
    string HashPan(string pan);

    /// <summary>Masks PAN — e.g. 4581234567897890 → 458123******7890</summary>
    string MaskPan(string pan);

    /// <summary>Returns first 6 digits (BIN).</summary>
    string GetBin(string pan);

    /// <summary>Returns last 4 digits.</summary>
    string GetLast4(string pan);

    /// <summary>Converts MM/YY to YYMM for ISO field DE14.</summary>
    string ToIsoExpiry(string month, string year);
}
