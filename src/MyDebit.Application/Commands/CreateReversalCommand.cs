using System.Text.Json;
using MyDebit.Application.DTOs;
using MyDebit.Application.Services;
using MyDebit.Contracts.Events;
using MyDebit.Domain.Entities;
using MyDebit.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace MyDebit.Application.Commands;

public class CreateReversalCommand
{
    public ReversalRequestDto Request { get; set; } = null!;
    public string ClientIp { get; set; } = string.Empty;
}

public class CreateReversalResult
{
    public bool Success { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public string? ReversalUUID { get; set; }
    public string? ReversalNo { get; set; }
    public string? OriginalTransactionUUID { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string? TerminalId { get; set; }
}

public interface ICreateReversalHandler
{
    Task<CreateReversalResult> HandleAsync(CreateReversalCommand command);
}

public class CreateReversalHandler : ICreateReversalHandler
{
    private readonly IMerchantRepository _merchantRepo;
    private readonly ITransactionRepository _txnRepo;
    private readonly IEventOutboxRepository _outboxRepo;
    private readonly IChecksumService _checksumService;
    private readonly IIdempotencyKeyRepository _idempotencyRepo;
    private readonly ITerminalRepository _terminalRepo;
    private readonly ITransactionAuditLogRepository _auditRepo;
    private readonly IRequestLockService _lockService;
    private readonly ILogger<CreateReversalHandler> _logger;

    public CreateReversalHandler(
        IMerchantRepository merchantRepo,
        ITransactionRepository txnRepo,
        IEventOutboxRepository outboxRepo,
        IChecksumService checksumService,
        IIdempotencyKeyRepository idempotencyRepo,
        ITerminalRepository terminalRepo,
        ITransactionAuditLogRepository auditRepo,
        IRequestLockService lockService,
        ILogger<CreateReversalHandler> logger)
    {
        _merchantRepo = merchantRepo;
        _txnRepo = txnRepo;
        _outboxRepo = outboxRepo;
        _checksumService = checksumService;
        _idempotencyRepo = idempotencyRepo;
        _terminalRepo = terminalRepo;
        _auditRepo = auditRepo;
        _lockService = lockService;
        _logger = logger;
    }

    public async Task<CreateReversalResult> HandleAsync(CreateReversalCommand command)
    {
        var req = command.Request;
        var now = DateTime.UtcNow;

        // 1. Validate merchant
        var merchant = await _merchantRepo.GetByCodeAsync(req.MerchantCode);
        if (merchant is null)
        {
            await WriteAuditAsync(null, null, null, req, "REVERSAL_REJECTED",
                new { reason = "MerchantNotFound", merchantCode = req.MerchantCode }, now);
            return Fail(GatewayCodes.MerchantNotFound, "Merchant code not found.");
        }
        if (merchant.Status != "ACTIVE")
        {
            await WriteAuditAsync(null, merchant.Id, null, req, "REVERSAL_REJECTED",
                new { reason = "MerchantInactive", merchantCode = req.MerchantCode }, now);
            return Fail(GatewayCodes.MerchantInactive, "Merchant account is not active.");
        }

        // 1b. Validate terminal
        if (string.IsNullOrWhiteSpace(req.TerminalId))
        {
            await WriteAuditAsync(null, merchant.Id, null, req, "REVERSAL_REJECTED",
                new { reason = "TerminalIdMissing" }, now);
            return Fail(GatewayCodes.InvalidTerminalId, "TerminalId is required.");
        }
        var terminal = await _terminalRepo.GetByTerminalIdAndMerchantAsync(req.TerminalId, merchant.Id);
        if (terminal is null)
        {
            await WriteAuditAsync(null, merchant.Id, null, req, "REVERSAL_REJECTED",
                new { reason = "TerminalNotFound", terminalId = req.TerminalId }, now);
            return Fail(GatewayCodes.InvalidTerminalId, "Terminal not found for this merchant.");
        }
        if (terminal.Status?.ToUpperInvariant() != "ACTIVE")
        {
            await WriteAuditAsync(null, merchant.Id, null, req, "REVERSAL_REJECTED",
                new { reason = "TerminalInactive", terminalId = req.TerminalId }, now);
            return Fail(GatewayCodes.InvalidTerminalId, "Terminal is not active.");
        }

        // 2. Validate checksum: merchantCode + transactionId + originalTransactionUUID
        var payload = $"{req.MerchantCode}{req.TransactionId}{req.OriginalTransactionUUID}{merchant.MerchantSecret}";
        if (!_checksumService.ValidateRaw(payload, merchant.MerchantSecret, req.Checksum))
        {
            _logger.LogWarning("Reversal checksum failed for merchant {Code}", req.MerchantCode);
            await WriteAuditAsync(null, merchant.Id, null, req, "REVERSAL_REJECTED",
                new { reason = "ChecksumFailed" }, now);
            return Fail(GatewayCodes.InvalidChecksum, "Checksum validation failed.");
        }

        // 3. Dedup check — Redis fast path, then DB idempotency
        var dedupKey = $"reversal:dedup:{req.OriginalTransactionUUID}";
        if (await _lockService.ExistsAsync(dedupKey))
        {
            await WriteAuditAsync(null, merchant.Id, null, req, "REVERSAL_REJECTED",
                new { reason = "RedisDuplicate", originalTransactionUUID = req.OriginalTransactionUUID }, now);
            return Fail(GatewayCodes.DuplicateTransaction, "A reversal for this transaction has already been submitted.");
        }

        var existing = await _idempotencyRepo.GetAsync(req.TransactionId, merchant.Id.ToString());
        if (existing?.TransactionUUID is not null)
        {
            await WriteAuditAsync(null, merchant.Id, existing.TransactionUUID, req,
                "REVERSAL_DUPLICATE",
                new { originalTransactionUUID = req.OriginalTransactionUUID }, now);
            return Fail(GatewayCodes.DuplicateTransaction, "A reversal with this transaction ID has already been submitted.");
        }

        // 3b. Redis lock — prevents race between simultaneous reversal requests for the same original UUID
        var lockKey = $"reversal:lock:{req.OriginalTransactionUUID}";
        if (!await _lockService.TryAcquireAsync(lockKey))
        {
            await WriteAuditAsync(null, merchant.Id, null, req, "REVERSAL_REJECTED",
                new { reason = "DuplicateRequestInFlight" }, now);
            return Fail(GatewayCodes.InvalidRequest,
                "A reversal request for this transaction is already being processed.");
        }

        try
        {

        // 4. Validate original transaction
        var original = await _txnRepo.GetByUuidAsync(req.OriginalTransactionUUID);
        if (original is null)
        {
            await WriteAuditAsync(null, merchant.Id, null, req, "REVERSAL_REJECTED",
                new { reason = "OriginalTxnNotFound", originalTransactionUUID = req.OriginalTransactionUUID }, now);
            return Fail(GatewayCodes.InvalidRequest, "Original transaction not found.");
        }
        if (original.MerchantId != merchant.Id)
        {
            await WriteAuditAsync(original.Id, merchant.Id, req.OriginalTransactionUUID, req, "REVERSAL_REJECTED",
                new { reason = "MerchantMismatch" }, now);
            return Fail(GatewayCodes.InvalidRequest, "Original transaction does not belong to this merchant.");
        }
        if (original.Status == "REVERSED")
        {
            await WriteAuditAsync(original.Id, merchant.Id, req.OriginalTransactionUUID, req, "REVERSAL_REJECTED",
                new { reason = "AlreadyReversed", status = original.Status }, now);
            return Fail(GatewayCodes.InvalidRequest, "Transaction has already been reversed.");
        }
        if (original.Status != "APPROVED")
        {
            await WriteAuditAsync(original.Id, merchant.Id, req.OriginalTransactionUUID, req, "REVERSAL_REJECTED",
                new { reason = "InvalidOriginalStatus", status = original.Status }, now);
            return Fail(GatewayCodes.InvalidRequest, $"Cannot reverse a transaction with status '{original.Status}'.");
        }
        if (original.IsReversal)
        {
            await WriteAuditAsync(original.Id, merchant.Id, req.OriginalTransactionUUID, req, "REVERSAL_REJECTED",
                new { reason = "CannotReverseReversal" }, now);
            return Fail(GatewayCodes.InvalidRequest, "A reversal transaction cannot be reversed again.");
        }

        // Check for an in-flight or already-completed reversal child
        var existingReversal = await _txnRepo.GetReversalByParentUuidAsync(original.TransactionUUID);
        if (existingReversal is not null)
        {
            var msg = existingReversal.Status switch
            {
                "REVERSED"       => "Transaction has already been reversed.",
                "INIT" or "SENT" => "A reversal is already in progress for this transaction.",
                _                => null   // FAILED/DECLINED — allow re-attempt
            };
            if (msg is not null)
            {
                await WriteAuditAsync(original.Id, merchant.Id, req.OriginalTransactionUUID, req,
                    "REVERSAL_REJECTED",
                    new { reason = "DuplicateReversal", existingStatus = existingReversal.Status }, now);
                return Fail(GatewayCodes.InvalidRequest, msg);
            }
        }

        // 5. Create reversal transaction (INIT)
        var reversalUuid = Guid.NewGuid().ToString();

        var reversalTxn = new Transaction
        {
            TransactionUUID       = reversalUuid,
            TransactionNo         = string.Empty,
            MerchantId            = merchant.Id,
            TerminalId            = req.TerminalId,
            Amount                = original.Amount,
            Currency              = original.Currency,
            ProcessingCode        = "200000",
            IsoMTI                = "0400",
            Status                = "INIT",
            IsReversal            = true,
            ParentTxnUUID         = original.TransactionUUID,
            IsoPAN                = original.IsoPAN,
            Bin                   = original.Bin,
            MerchantTransactionId = req.TransactionId,
            OrderReference        = original.OrderReference,
            CreatedOn             = now
        };

        var reversalId  = await _txnRepo.InsertAsync(reversalTxn);
        var dailySeq    = await _txnRepo.GetTodayCountAsync();
        var sgtDate     = now.AddHours(8).ToString("yyyyMMdd");
        var reversalNo  = "T" + sgtDate + dailySeq.ToString().PadLeft(7, '0');
        await _txnRepo.UpdateTransactionNoAsync(reversalId, reversalNo);

        // 6. Queue outbox event → txn.reversal
        var eventPayload = System.Text.Json.JsonSerializer.Serialize(new ReversalRequestEvent(
            ReversalUUID:            reversalUuid,
            ReversalNo:              reversalNo,
            OriginalTransactionUUID: original.TransactionUUID,
            MerchantCode:            req.MerchantCode,
            TerminalId:              req.TerminalId,    
            Amount:                  original.Amount,
            Currency:                original.Currency,
            OriginalStan:            original.IsoStan,
            OriginalApprovalCode:    original.ApprovalCode,
            IsoExpiry:               null,
            ProcessingCode:          "200000"
        ));

        await _outboxRepo.InsertAsync(new EventOutbox
        {
            TransactionId = reversalId,
            AggregateId   = reversalUuid,
            EventType     = "txn.reversal",
            Payload       = eventPayload,
            Status        = "PENDING",
            CreatedOn     = now
        });

        // 7. Register idempotency key
        await _idempotencyRepo.InsertAsync(new IdempotencyKey
        {
            Key             = req.TransactionId,
            MerchantId      = merchant.Id.ToString(),
            TransactionUUID = reversalUuid,
            CreatedOn       = now
        });

        // 8. Set Redis dedup marker so repeat requests are rejected immediately (24h TTL)
        await _lockService.SetWithTtlAsync(dedupKey, TimeSpan.FromHours(24));

        // 10. Write audit log — REVERSAL_INITIATED
        await WriteAuditAsync(reversalId, merchant.Id, reversalUuid, req, "REVERSAL_INITIATED",
            new
            {
                reversalNo              = reversalNo,
                originalTransactionUUID = original.TransactionUUID,
                amount                  = original.Amount,
                currency                = original.Currency,
                terminalId              = req.TerminalId
            }, now);

        _logger.LogInformation("Reversal {UUID} created for original {OrigUUID}", reversalUuid, original.TransactionUUID);

        return new CreateReversalResult
        {
            Success                 = true,
            ReversalUUID            = reversalUuid,
            ReversalNo              = reversalNo,
            OriginalTransactionUUID = original.TransactionUUID,
            Amount                  = original.Amount,
            Currency                = original.Currency,
            TerminalId              = req.TerminalId
        };

        } // end try
        finally
        {
            await _lockService.ReleaseAsync(lockKey);
        }
    }

    private static CreateReversalResult Fail(string code, string message) =>
        new() { Success = false, ErrorCode = code, ErrorMessage = message };

    /// <summary>
    /// Writes a single audit row to transactionauditlog.
    /// PCI-DSS: <paramref name="dataObj"/> must never contain PAN, CVV, or PIN.
    /// </summary>
    private Task WriteAuditAsync(
        long? transactionId,
        int? merchantId,
        string? transactionUuid,
        ReversalRequestDto req,
        string action,
        object dataObj,
        DateTime occurredOn)
    {
        return _auditRepo.InsertAsync(new TransactionAuditLog
        {
            Entity                = "Reversal",
            EntityId              = transactionUuid ?? req.OriginalTransactionUUID,
            TransactionId         = transactionId,
            TransactionUUID       = transactionUuid,
            Action                = action,
            Data                  = JsonSerializer.Serialize(dataObj),
            MerchantId            = merchantId,
            MerchantTransactionId = req.TransactionId,
            OrderReference        = null,   // no order reference on reversal requests
            CreatedOn             = occurredOn
        });
    }
}
