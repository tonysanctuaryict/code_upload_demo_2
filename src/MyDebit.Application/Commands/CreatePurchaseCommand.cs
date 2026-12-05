using MyDebit.Application.DTOs;
using MyDebit.Application.Services;
using MyDebit.Contracts.Events;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace MyDebit.Application.Commands;

public class CreatePurchaseCommand
{
    public PurchaseRequestDto Request { get; set; } = null!;
    public string ClientIp { get; set; } = string.Empty;
}

public class CreatePurchaseResult
{
    public bool Success { get; set; }
    public string? ErrorCode { get; set; }    // GatewayCodes constant
    public string? ErrorMessage { get; set; }
    public PurchaseResponseDto? Response { get; set; }

    // Card data for response building (masked only — no raw PAN)
    public string? MaskedPan { get; set; }
    public string? CardBin { get; set; }
    public string? CardLast4 { get; set; }
    public string? TerminalId { get; set; }
}

public interface ICreatePurchaseHandler
{
    Task<CreatePurchaseResult> HandleAsync(CreatePurchaseCommand command);
}

public class CreatePurchaseHandler : ICreatePurchaseHandler
{
    private readonly IMerchantRepository _merchantRepo;
    private readonly ITransactionRepository _txnRepo;
    private readonly IEventOutboxRepository _outboxRepo;
    private readonly IChecksumService _checksumService;
    private readonly ICardHashService _cardHashService;
    private readonly IFieldEncryptionService _fieldEncryption;
    private readonly IIdempotencyKeyRepository _idempotencyRepo;
    private readonly ITerminalRepository _terminalRepo;
    private readonly IRequestLockService _lockService;
    private readonly ILogger<CreatePurchaseHandler> _logger;

    public CreatePurchaseHandler(
        IMerchantRepository merchantRepo,
        ITransactionRepository txnRepo,
        IEventOutboxRepository outboxRepo,
        IChecksumService checksumService,
        ICardHashService cardHashService,
        IFieldEncryptionService fieldEncryption,
        IIdempotencyKeyRepository idempotencyRepo,
        ITerminalRepository terminalRepo,
        IRequestLockService lockService,
        ILogger<CreatePurchaseHandler> logger)
    {
        _merchantRepo = merchantRepo;
        _txnRepo = txnRepo;
        _outboxRepo = outboxRepo;
        _checksumService = checksumService;
        _cardHashService = cardHashService;
        _fieldEncryption = fieldEncryption;
        _idempotencyRepo = idempotencyRepo;
        _terminalRepo = terminalRepo;
        _lockService = lockService;
        _logger = logger;
    }

    public async Task<CreatePurchaseResult> HandleAsync(CreatePurchaseCommand command)
    {
        var req = command.Request;

        // 1. Validate merchant
        var merchant = await _merchantRepo.GetByCodeAsync(req.MerchantCode);
        if (merchant is null)
        {
            _logger.LogWarning("Merchant not found: {Code}", req.MerchantCode);
            return Fail(GatewayCodes.MerchantNotFound, "Merchant code not found in the system.");
        }
        if (merchant.Status != "ACTIVE")
        {
            _logger.LogWarning("Merchant inactive: {Code}", req.MerchantCode);
            return Fail(GatewayCodes.MerchantInactive, "Merchant account is not active.");
        }

        // 1b. Validate terminal
        if (string.IsNullOrWhiteSpace(req.TerminalId))
            return Fail(GatewayCodes.InvalidTerminalId, "TerminalId is required.");

        var terminal = await _terminalRepo.GetByTerminalIdAndMerchantAsync(req.TerminalId, merchant.Id);
        if (terminal is null)
        {
            _logger.LogWarning("Terminal not found: {TID} for merchant {Code}", req.TerminalId, req.MerchantCode);
            return Fail(GatewayCodes.InvalidTerminalId, "Terminal not found for this merchant.");
        }
        if (terminal.Status != "ACTIVE")
        {
            _logger.LogWarning("Terminal inactive: {TID}", req.TerminalId);
            return Fail(GatewayCodes.InvalidTerminalId, "Terminal is not active.");
        }

        // 2. Validate checksum — MUST be first security gate
        var checksumValid = _checksumService.Validate(
            merchantCode: req.MerchantCode,
            transactionId: req.Authentication.TransactionId,
            amount: req.Order.Amount,
            currency: req.Order.Currency,
            orderReference: req.Order.Reference,
            merchantSecret: merchant.MerchantSecret,
            providedChecksum: req.Checksum);

        if (!checksumValid)
        {
            _logger.LogWarning("Checksum validation failed for merchant {Code}", req.MerchantCode);
            return Fail(GatewayCodes.InvalidChecksum, "Checksum validation failed. Verify the HMAC-SHA256 signature.");
        }

        // 3. Dedup check — Redis fast path, then DB idempotency
        var idempotencyKey = req.Authentication.TransactionId;
        var dedupKey = $"purchase:dedup:{merchant.Id}:{idempotencyKey}";
        if (await _lockService.ExistsAsync(dedupKey))
        {
            _logger.LogInformation("Redis dedup hit for purchase transactionId {Id}", idempotencyKey);
            return Fail(GatewayCodes.DuplicateTransaction, "A purchase with this transaction ID has already been submitted.");
        }

        var existing = await _idempotencyRepo.GetAsync(idempotencyKey, merchant.Id.ToString());
        if (existing is not null && existing.Response is not null)
        {
            _logger.LogInformation("Idempotency dedup hit for purchase transactionId {Id}", idempotencyKey);
            return Fail(GatewayCodes.DuplicateTransaction, "A purchase with this transaction ID has already been submitted.");
        }

        // 3b. Redis lock — prevents race between simultaneous requests for the same transaction ID
        var lockKey = $"purchase:lock:{merchant.Id}:{idempotencyKey}";
        if (!await _lockService.TryAcquireAsync(lockKey))
            return Fail(GatewayCodes.InvalidRequest,
                "A purchase with this transaction ID is already being processed.");

        try
        {

        // 4. Broader duplicate check — same terminal + transactionId + order reference
        var dup = await _txnRepo.FindDuplicatePurchaseAsync(merchant.Id, req.TerminalId, req.Authentication.TransactionId, req.Order.Reference);
        if (dup is not null)
            return Fail(GatewayCodes.DuplicateTransaction, "A duplicate purchase already exists for this terminal and order.");

        // 5. Build card safe data (PAN only in memory — never persisted as-is)
        var pan = req.SourceOfFunds.Provided.Card.Number;
        var maskedPan = _cardHashService.MaskPan(pan);
        var cardBin = _cardHashService.GetBin(pan);
        var cardLast4 = _cardHashService.GetLast4(pan);
        var isoExpiry = _cardHashService.ToIsoExpiry(
            req.SourceOfFunds.Provided.Card.Expiry.Month,
            req.SourceOfFunds.Provided.Card.Expiry.Year);

        // 6. Generate TransactionNo: T + yyyyMMdd + 7-digit seq (from DB auto-increment)
        var now = DateTime.UtcNow;
        var txnUuid = Guid.NewGuid().ToString();

        if (!decimal.TryParse(req.Order.Amount, out var amount))
            return Fail(GatewayCodes.InvalidAmount, "The amount field is missing or not a valid number.");

        var transaction = new Transaction
        {
            TransactionUUID       = txnUuid,
            TransactionNo         = string.Empty,
            MerchantId            = merchant.Id,
            TerminalId            = req.TerminalId,
            Amount                = amount,
            Currency              = req.Order.Currency,
            ProcessingCode        = "000000",
            IsoMTI                = "0200",
            Status                = "INIT",
            IsoPAN                = cardBin + "xxxxxx" + cardLast4,
            Bin                   = cardBin,
            MerchantTransactionId = req.Authentication.TransactionId,
            OrderReference        = req.Order.Reference,
            CreatedOn             = now
        };

        var txnId    = await _txnRepo.InsertAsync(transaction);
        var dailySeq = await _txnRepo.GetTodayCountAsync();
        var sgtDate  = now.AddHours(8).ToString("yyyyMMdd");
        var txnNo    = "T" + sgtDate + dailySeq.ToString().PadLeft(7, '0');
        await _txnRepo.UpdateTransactionNoAsync(txnId, txnNo);

        // 7. Insert Outbox Event (txn.request)
        // Pan and ExpiryYYMM are AES-256-GCM encrypted before persisting to the outbox (PCI DSS).
        var eventPayload = System.Text.Json.JsonSerializer.Serialize(new TransactionRequestEvent(
            TransactionUUID: txnUuid,
            TransactionNo: txnNo,
            MerchantCode: req.MerchantCode,
            TerminalId: req.TerminalId,
            Amount: amount,
            Currency: req.Order.Currency,
            OrderReference: req.Order.Reference,
            Pan: _fieldEncryption.Encrypt(pan),
            ExpiryYYMM: _fieldEncryption.Encrypt(isoExpiry),
            ProcessingCode: "000000",
            EncryptedTrack2Data: req.SourceOfFunds?.Provided?.Card?.Track2Data is { } t2
                ? _fieldEncryption.Encrypt(t2)
                : null,
            MerchantNameLocation: req.MerchantNameLocation
        ));

        var outbox = new EventOutbox
        {
            TransactionId = txnId,
            AggregateId = txnUuid,
            EventType = "txn.request",
            Payload = eventPayload,
            Status = "PENDING",
            CreatedOn = now
        };

        await _outboxRepo.InsertAsync(outbox);

        // 8. Register idempotency key
        await _idempotencyRepo.InsertAsync(new IdempotencyKey
        {
            Key = idempotencyKey,
            MerchantId = merchant.Id.ToString(),
            TransactionId = txnId,
            TransactionUUID = txnUuid,
            CreatedOn = now
        });

        // 9. Set Redis dedup marker so repeat requests are rejected immediately (24h TTL)
        await _lockService.SetWithTtlAsync(dedupKey, TimeSpan.FromHours(24));

        _logger.LogInformation("Transaction {UUID} created with status INIT", txnUuid);

        return new CreatePurchaseResult
        {
            Success = true,
            MaskedPan = maskedPan,
            CardBin = cardBin,
            CardLast4 = cardLast4,
            TerminalId = req.TerminalId,
            Response = new PurchaseResponseDto
            {
                TransactionUUID = txnUuid,
                TransactionNo = txnNo,
                Status = "PENDING"
            }
        };

        } // end try
        finally
        {
            await _lockService.ReleaseAsync(lockKey);
        }
    }

    private static CreatePurchaseResult Fail(string code, string message) =>
        new() { Success = false, ErrorCode = code, ErrorMessage = message };
}
