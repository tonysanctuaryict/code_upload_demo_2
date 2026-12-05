using MyDebit.Application.Commands;
using MyDebit.Application.DTOs;
using Microsoft.AspNetCore.Mvc;

namespace MyDebit.Api.Controllers;

[ApiController]
[Route("api/v1/payments")]
public class PaymentsController : ControllerBase
{
    private readonly ICreatePurchaseHandler  _handler;
    private readonly ICreateReversalHandler  _reversalHandler;
    private readonly ILogger<PaymentsController> _logger;

    public PaymentsController(
        ICreatePurchaseHandler  handler,
        ICreateReversalHandler  reversalHandler,
        ILogger<PaymentsController> logger)
    {
        _handler         = handler;
        _reversalHandler = reversalHandler;
        _logger          = logger;
    }

    /// <summary>
    /// Initiates a MyDebit purchase transaction.
    /// Authentication is via HMAC-SHA256 checksum.
    /// </summary>
    [HttpPost("purchase")]
    [ProducesResponseType(typeof(GatewayResponseDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(GatewayResponseDto), StatusCodes.Status400BadRequest)]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("payments")]
    public async Task<IActionResult> Purchase([FromBody] PurchaseRequestDto request)
    {
        if (!ModelState.IsValid)
            return BadRequest(BuildErrorResponse(request, GatewayCodes.InvalidRequest,
                "The request body is malformed or missing required fields."));

        var now       = DateTime.UtcNow;
        var clientIp  = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var userAgent = HttpContext.Request.Headers.UserAgent.FirstOrDefault();

        var command = new CreatePurchaseCommand
        {
            Request  = request,
            ClientIp = clientIp
        };

        var result = await _handler.HandleAsync(command);

        if (!result.Success)
        {
            _logger.LogWarning("Purchase rejected [{Code}]: {Msg}", result.ErrorCode, result.ErrorMessage);
            return BadRequest(BuildErrorResponse(
                request, result.ErrorCode!, result.ErrorMessage!,
                clientIp, userAgent, now));
        }

        var resp = result.Response!;
        _ = decimal.TryParse(request.Order.Amount, out var orderAmount);

        var successResponse = new GatewayResponseDto
        {
            CorrelationId = request.Authentication.TransactionId,
            Device        = new DeviceDto { Browser = userAgent, IpAddress = clientIp },
            MerchantCode  = request.MerchantCode,
            Order = new GatewayOrderDto
            {
                Amount                = orderAmount,
                Currency              = request.Order.Currency,
                Id                    = request.Order.Reference,
                Status                = "PENDING",
                CreationTime          = now,
                LastUpdatedTime       = now,
                TotalAuthorizedAmount = 0,
                TotalCapturedAmount   = 0,
                TotalRefundedAmount   = 0
            },
            Response = new GatewayResultDto
            {
                GatewayCode           = GatewayCodes.Pending,
                GatewayRecommendation = GatewayCodes.RecommendProceed
            },
            Result        = "PENDING",
            SourceOfFunds = BuildSourceOfFunds(request, result.MaskedPan),
            TimeOfRecord     = now,
            TimeOfLastUpdate = now,
            Transaction = new GatewayTransactionDto
            {
                Acquirer        = new GatewayAcquirerDto { MerchantTerminalId = result.TerminalId },
                Amount          = orderAmount,
                Currency        = request.Order.Currency,
                TransactionUUID = resp.TransactionUUID,
                TransactionNo   = resp.TransactionNo,
                Type            = "PAYMENT"
            },
            Version = "1"
        };

        return Accepted(successResponse);
    }

    // ── Reversal ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Initiates a reversal for a previously APPROVED transaction.
    /// Checksum payload: merchantCode + transactionId + originalTransactionUUID
    /// </summary>
    [HttpPost("reversal")]
    [ProducesResponseType(typeof(GatewayResponseDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(GatewayResponseDto), StatusCodes.Status400BadRequest)]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("payments")]
    public async Task<IActionResult> Reversal([FromBody] ReversalRequestDto request)
    {
        if (!ModelState.IsValid)
            return BadRequest(BuildReversalErrorResponse(request, GatewayCodes.InvalidRequest,
                "The request body is malformed or missing required fields."));

        var now      = DateTime.UtcNow;
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var browser  = HttpContext.Request.Headers.UserAgent.FirstOrDefault();

        var result = await _reversalHandler.HandleAsync(new CreateReversalCommand
        {
            Request  = request,
            ClientIp = clientIp
        });

        if (!result.Success)
        {
            _logger.LogWarning("Reversal rejected [{Code}]: {Msg}", result.ErrorCode, result.ErrorMessage);
            return BadRequest(BuildReversalErrorResponse(request, result.ErrorCode!, result.ErrorMessage!,
                clientIp, browser, now));
        }

        var successResponse = new GatewayResponseDto
        {
            CorrelationId = request.TransactionId,
            Device        = new DeviceDto { Browser = browser, IpAddress = clientIp },
            MerchantCode  = request.MerchantCode,
            Order = new GatewayOrderDto
            {
                Amount          = result.Amount,
                Currency        = result.Currency,
                Id              = result.OriginalTransactionUUID ?? string.Empty,
                Status          = "PENDING",
                CreationTime    = now,
                LastUpdatedTime = now
            },
            Response = new GatewayResultDto
            {
                GatewayCode           = GatewayCodes.Pending,
                GatewayRecommendation = GatewayCodes.RecommendProceed
            },
            Result        = "PENDING",
            SourceOfFunds = new GatewaySourceOfFundsDto { Type = "CARD" },
            TimeOfRecord     = now,
            TimeOfLastUpdate = now,
            Transaction = new GatewayTransactionDto
            {
                Acquirer        = new GatewayAcquirerDto { MerchantTerminalId = result.TerminalId },
                Amount          = result.Amount,
                Currency        = result.Currency,
                TransactionUUID = result.ReversalUUID ?? string.Empty,
                TransactionNo   = result.ReversalNo   ?? string.Empty,
                Type            = "REVERSAL"
            },
            Version = "1"
        };

        return Accepted(successResponse);
    }

    // ── Purchase helpers ──────────────────────────────────────────────────────

    private static GatewayResponseDto BuildReversalErrorResponse(
        ReversalRequestDto request,
        string code,
        string description,
        string? ipAddress = null,
        string? browser   = null,
        DateTime? now     = null)
    {
        var ts = now ?? DateTime.UtcNow;
        return new GatewayResponseDto
        {
            CorrelationId = request.TransactionId,
            Device        = new DeviceDto { Browser = browser, IpAddress = ipAddress },
            MerchantCode  = request.MerchantCode,
            Order = new GatewayOrderDto
            {
                Status          = "ERROR",
                CreationTime    = ts,
                LastUpdatedTime = ts
            },
            Response = new GatewayResultDto
            {
                GatewayCode           = code,
                GatewayRecommendation = GatewayCodes.GetRecommendation(code)
            },
            Result           = "ERROR",
            SourceOfFunds    = new GatewaySourceOfFundsDto { Type = "CARD" },
            TimeOfRecord     = ts,
            TimeOfLastUpdate = ts,
            Transaction      = new GatewayTransactionDto { Type = "REVERSAL" },
            Error = new GatewayErrorDto { Code = code, Description = description },
            Version = "1"
        };
    }

    private static GatewayResponseDto BuildErrorResponse(
        PurchaseRequestDto request,
        string code,
        string description,
        string? ipAddress = null,
        string? browser   = null,
        DateTime? now     = null)
    {
        var ts     = now ?? DateTime.UtcNow;
        _ = decimal.TryParse(request.Order?.Amount, out var amount);

        return new GatewayResponseDto
        {
            CorrelationId = request.Authentication?.TransactionId ?? string.Empty,
            Device        = new DeviceDto { Browser = browser, IpAddress = ipAddress },
            MerchantCode  = request.MerchantCode,
            Order = new GatewayOrderDto
            {
                Amount          = amount,
                Currency        = request.Order?.Currency ?? string.Empty,
                Id              = request.Order?.Reference ?? string.Empty,
                Status          = "ERROR",
                CreationTime    = ts,
                LastUpdatedTime = ts
            },
            Response = new GatewayResultDto
            {
                GatewayCode           = code,
                GatewayRecommendation = GatewayCodes.GetRecommendation(code)
            },
            Result        = "ERROR",
            SourceOfFunds = BuildSourceOfFunds(request, maskedPan: null),
            TimeOfRecord     = ts,
            TimeOfLastUpdate = ts,
            Transaction = new GatewayTransactionDto
            {
                Amount   = amount,
                Currency = request.Order?.Currency ?? string.Empty,
                Type     = "PAYMENT"
            },
            Error = new GatewayErrorDto
            {
                Code        = code,
                Description = description
            },
            Version = "1"
        };
    }

    private static GatewaySourceOfFundsDto BuildSourceOfFunds(
        PurchaseRequestDto request, string? maskedPan)
    {
        var cardInput = request.SourceOfFunds?.Provided?.Card;

        return new GatewaySourceOfFundsDto
        {
            Type = request.SourceOfFunds?.Type ?? "CARD",
            Provided = new GatewayProvidedDto
            {
                Card = cardInput is null ? null : new GatewayCardDto
                {
                    Number = maskedPan ?? MaskFallback(cardInput.Number),
                    Brand  = DetectBrand(cardInput.Number),
                    Scheme = DetectBrand(cardInput.Number),
                    Expiry = new GatewayExpiryDto
                    {
                        Month = cardInput.Expiry.Month,
                        Year  = cardInput.Expiry.Year
                    }
                }
            }
        };
    }

    /// <summary>Detect card brand from PAN prefix.</summary>
    internal static string DetectBrand(string pan)
    {
        if (string.IsNullOrWhiteSpace(pan) || pan.Length < 2) return "UNKNOWN";
        if (pan.StartsWith('4')) return "VISA";
        if (pan.Length >= 4 && int.TryParse(pan[..4], out var p4) && p4 >= 2221 && p4 <= 2720)
            return "MASTERCARD";
        if (int.TryParse(pan[..2], out var p2))
        {
            if (p2 >= 51 && p2 <= 55) return "MASTERCARD";
            if (p2 is 34 or 37)       return "AMEX";
        }
        return "UNKNOWN";
    }

    /// <summary>Fallback mask when the handler did not produce a masked PAN (early error path).</summary>
    internal static string MaskFallback(string pan)
    {
        if (string.IsNullOrWhiteSpace(pan) || pan.Length < 10) return "****";
        return pan[..6] + new string('x', pan.Length - 10) + pan[^4..];
    }
}

