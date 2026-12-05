namespace MyDebit.Application.DTOs;

/// <summary>
/// Gateway error codes returned in response.gatewayCode and error.code.
/// </summary>
public static class GatewayCodes
{
    // ── Success / Pending ───────────────────────────────────────────
    public const string Pending          = "PENDING";
    public const string Approved         = "APPROVED";
    public const string Declined         = "DECLINED";

    // ── Validation errors ───────────────────────────────────────────
    public const string InvalidChecksum        = "INVALID_CHECKSUM";
    public const string MerchantNotFound       = "MERCHANT_NOT_FOUND";
    public const string MerchantInactive       = "MERCHANT_INACTIVE";
    public const string InvalidTerminalId      = "INVALID_TERMINAL";
    public const string InvalidAmount          = "INVALID_AMOUNT";
    public const string InvalidRequest         = "INVALID_REQUEST";
    public const string DuplicateTransaction   = "DUPLICATE_TRANSACTION";

    // ── Processing errors ───────────────────────────────────────────
    public const string SystemError            = "SYSTEM_ERROR";
    public const string Timeout                = "TIMEOUT";

    // ── Recommendations ─────────────────────────────────────────────
    public const string RecommendProceed       = "PROCEED";
    public const string RecommendDoNotProceed  = "DO_NOT_PROCEED";
    public const string RecommendRetry         = "RETRY";

    /// <summary>Returns a human-readable description for a given gateway code.</summary>
    public static string GetDescription(string code) => code switch
    {
        Pending               => "Transaction is being processed.",
        Approved              => "Transaction approved.",
        Declined              => "Transaction declined by the issuer.",
        InvalidChecksum       => "Checksum validation failed. Verify the HMAC-SHA256 signature.",
        MerchantNotFound      => "Merchant code not found in the system.",
        MerchantInactive      => "Merchant account is not active.",
        InvalidAmount         => "The amount field is missing or invalid.",
        InvalidRequest        => "The request body is malformed or missing required fields.",
        DuplicateTransaction  => "A transaction with this ID has already been processed.",
        SystemError           => "An internal gateway error occurred. Contact support.",
        Timeout               => "The downstream switch did not respond in time.",
        _                     => "Unknown gateway response code."
    };

    /// <summary>Maps a gateway code to the appropriate recommendation.</summary>
    public static string GetRecommendation(string code) => code switch
    {
        Pending        => RecommendProceed,
        Approved       => RecommendProceed,
        SystemError    => RecommendRetry,
        Timeout        => RecommendRetry,
        _              => RecommendDoNotProceed
    };
}
