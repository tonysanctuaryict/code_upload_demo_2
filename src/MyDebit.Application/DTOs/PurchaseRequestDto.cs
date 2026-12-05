namespace MyDebit.Application.DTOs;

public class PurchaseRequestDto
{
    public string ApiOperation { get; set; } = string.Empty;
    public string MerchantCode { get; set; } = string.Empty;
    public string TerminalId { get; set; } = string.Empty;
    public AuthenticationDto Authentication { get; set; } = new();
    public OrderDto Order { get; set; } = new();
    public SourceOfFundsDto SourceOfFunds { get; set; } = new();
    public TransactionRefDto Transaction { get; set; } = new();
    public string Checksum { get; set; } = string.Empty;

    /// <summary>
    /// Optional override for DE43 (Card Acceptor Name/Location, max 40 chars).
    /// When not provided, the gateway uses the value from its configuration.
    /// </summary>
    public string? MerchantNameLocation { get; set; }
}

public class AuthenticationDto
{
    public string TransactionId { get; set; } = string.Empty;
}

public class OrderDto
{
    public string Amount { get; set; } = string.Empty;
    public string Currency { get; set; } = "MYR";
    public string Reference { get; set; } = string.Empty;
}

public class SourceOfFundsDto
{
    public ProvidedDto Provided { get; set; } = new();
    public string Type { get; set; } = "CARD";
}

public class ProvidedDto
{
    public CardInputDto Card { get; set; } = new();
}

public class CardInputDto
{
    public string Number { get; set; } = string.Empty;
    public ExpiryDto Expiry { get; set; } = new();

    /// <summary>
    /// Optional Track 2 equivalent data from a physical card reader (POS terminals).
    /// Format: {PAN}={YYMM}{ServiceCode}{DiscretionaryData}
    /// When provided, used directly for DE35. Sensitive — treated like PAN (AES-256-GCM encrypted in outbox).
    /// When absent, the gateway constructs Track 2 from PAN + Expiry.
    /// </summary>
    public string? Track2Data { get; set; }
}

public class ExpiryDto
{
    public string Month { get; set; } = string.Empty;
    public string Year { get; set; } = string.Empty;
}

public class TransactionRefDto
{
    public string Reference { get; set; } = string.Empty;
}
