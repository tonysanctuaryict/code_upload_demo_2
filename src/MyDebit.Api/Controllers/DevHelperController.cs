using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace MyDebit.Api.Controllers;

/// <summary>
/// Development-only helper — generates checksums for Postman testing.
/// Remove or restrict in production.
/// </summary>
[ApiController]
[Route("api/v1/dev")]
[ApiExplorerSettings(GroupName = "v1")]
public class DevHelperController : ControllerBase
{
    private readonly IWebHostEnvironment _env;

    public DevHelperController(IWebHostEnvironment env) => _env = env;

    /// <summary>
    /// Generates the HMAC-SHA256 checksum for a purchase request.
    /// Only available in Development environment.
    /// </summary>
    [HttpPost("checksum")]
    [ProducesResponseType(typeof(ChecksumResponse), StatusCodes.Status200OK)]
    public IActionResult ComputeChecksum([FromBody] ChecksumRequest request)
    {
        if (!_env.IsDevelopment())
            return NotFound();

        var payload = $"{request.MerchantCode}{request.TransactionId}{request.Amount}{request.Currency}{request.OrderReference}{request.MerchantSecret}";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(request.MerchantSecret));
        var hash = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToUpperInvariant();

        return Ok(new ChecksumResponse(
            Checksum: hash,
            Payload: payload,
            Algorithm: "HMAC-SHA256"
        ));
    }

    /// <summary>
    /// Generates the HMAC-SHA256 checksum that the gateway includes in webhook callbacks.
    /// Use this to verify the <c>checksum</c> field received in a purchase or reversal callback.
    /// Payload: merchantCode + merchantTransactionId + transactionUUID + status + responseCode + merchantSecret
    /// Only available in Development environment.
    /// </summary>
    [HttpPost("checksum-callback")]
    [ProducesResponseType(typeof(ChecksumResponse), StatusCodes.Status200OK)]
    public IActionResult ComputeCallbackChecksum([FromBody] CallbackChecksumRequest request)
    {
        if (!_env.IsDevelopment())
            return NotFound();

        var payload = $"{request.MerchantCode}{request.MerchantTransactionId}{request.TransactionUUID}{request.Status}{request.ResponseCode}{request.MerchantSecret}";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(request.MerchantSecret));
        var hash = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToUpperInvariant();

        return Ok(new ChecksumResponse(
            Checksum: hash,
            Payload: payload,
            Algorithm: "HMAC-SHA256"
        ));
    }

    /// <summary>
    /// Generates the HMAC-SHA256 checksum for a reversal request.
    /// Payload: merchantCode + transactionId + originalTransactionUUID
    /// Only available in Development environment.
    /// </summary>
    [HttpPost("checksum-reversal")]
    [ProducesResponseType(typeof(ChecksumResponse), StatusCodes.Status200OK)]
    public IActionResult ComputeReversalChecksum([FromBody] ReversalChecksumRequest request)
    {
        if (!_env.IsDevelopment())
            return NotFound();

        var payload = $"{request.MerchantCode}{request.TransactionId}{request.OriginalTransactionUUID}{request.MerchantSecret}";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(request.MerchantSecret));
        var hash = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToUpperInvariant();

        return Ok(new ChecksumResponse(
            Checksum: hash,
            Payload: payload,
            Algorithm: "HMAC-SHA256"
        ));
    }
}

public record ChecksumRequest(
    string MerchantCode,
    string TransactionId,
    string Amount,
    string Currency,
    string OrderReference,
    string MerchantSecret
);

public record ChecksumResponse(string Checksum, string Payload, string Algorithm);

public record ReversalChecksumRequest(
    string MerchantCode,
    string TransactionId,
    string OriginalTransactionUUID,
    string MerchantSecret
);

public record CallbackChecksumRequest(
    string MerchantCode,
    string MerchantTransactionId,
    string TransactionUUID,
    string Status,
    string ResponseCode,
    string MerchantSecret
);
