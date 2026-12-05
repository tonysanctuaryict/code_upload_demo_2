namespace MyDebit.Application.DTOs;

/// <summary>
/// Standardised gateway API response envelope.
/// Returned for both success and error cases.
/// </summary>
public class GatewayResponseDto
{
    public string CorrelationId { get; set; } = string.Empty;
    public DeviceDto? Device { get; set; }
    public string MerchantCode { get; set; } = string.Empty;
    public GatewayOrderDto? Order { get; set; }
    public GatewayResultDto Response { get; set; } = new();
    public string Result { get; set; } = string.Empty; // PENDING / SUCCESS / ERROR
    public GatewaySourceOfFundsDto? SourceOfFunds { get; set; }
    public DateTime TimeOfLastUpdate { get; set; }
    public DateTime TimeOfRecord { get; set; }
    public GatewayTransactionDto? Transaction { get; set; }
    public GatewayErrorDto? Error { get; set; }         // only present on ERROR result
    public string Version { get; set; } = "1";
}

public class DeviceDto
{
    public string? Browser { get; set; }
    public string? IpAddress { get; set; }
}

public class GatewayOrderDto
{
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;       // order reference
    public string Status { get; set; } = string.Empty;
    public DateTime CreationTime { get; set; }
    public DateTime LastUpdatedTime { get; set; }
    public decimal TotalAuthorizedAmount { get; set; }
    public decimal TotalCapturedAmount { get; set; }
    public decimal TotalRefundedAmount { get; set; }
}

public class GatewayResultDto
{
    public string GatewayCode { get; set; } = string.Empty;
    public string GatewayRecommendation { get; set; } = string.Empty;
}

public class GatewaySourceOfFundsDto
{
    public GatewayProvidedDto? Provided { get; set; }
    public string Type { get; set; } = "CARD";
}

public class GatewayProvidedDto
{
    public GatewayCardDto? Card { get; set; }
}

public class GatewayCardDto
{
    public string Brand { get; set; } = string.Empty;
    public GatewayExpiryDto Expiry { get; set; } = new();
    public string Number { get; set; } = string.Empty;  // masked only, e.g. 458123xxxxxx7890
    public string Scheme { get; set; } = string.Empty;
}

public class GatewayExpiryDto
{
    public string Month { get; set; } = string.Empty;
    public string Year { get; set; } = string.Empty;
}

public class GatewayTransactionDto
{
    public GatewayAcquirerDto Acquirer { get; set; } = new();
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string TransactionUUID { get; set; } = string.Empty;
    public string TransactionNo { get; set; } = string.Empty;
    public string Type { get; set; } = "PAYMENT";
    public string? ResponseCode { get; set; }
    public string? ApprovalCode { get; set; }
}

public class GatewayAcquirerDto
{
    public string? MerchantTerminalId { get; set; }
}

public class GatewayErrorDto
{
    public string Code { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}
