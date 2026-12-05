using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface ITransactionRepository
{
    Task<long> InsertAsync(Transaction transaction);
    Task<Transaction?> GetByUuidAsync(string transactionUuid);
    Task UpdateStatusAsync(string transactionUuid, string status, string? responseCode = null, string? approvalCode = null);
    Task UpdateStanAsync(string transactionUuid, string stan);
    Task<string> GenerateUniqueStanAsync();
    Task<int> GetTodayCountAsync();
    Task UpdateTransactionNoAsync(long id, string transactionNo);
    Task<Transaction?> GetReversalByParentUuidAsync(string parentTransactionUuid);
    Task<Transaction?> FindDuplicatePurchaseAsync(int merchantId, string terminalId, string transactionId, string orderReference);
}
