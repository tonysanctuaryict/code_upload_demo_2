using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface ITransactionAuditLogRepository
{
    /// <summary>
    /// Persists an audit log entry. The implementation MUST mask any PAN-like
    /// digit sequences in the Data field before writing to the database.
    /// </summary>
    Task<long> InsertAsync(TransactionAuditLog entry);
}
