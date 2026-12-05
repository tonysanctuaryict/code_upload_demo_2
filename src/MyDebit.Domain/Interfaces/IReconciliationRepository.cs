using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface IReconciliationRepository
{
    Task InsertAsync(Reconciliation reconciliation, CancellationToken ct = default);
}
