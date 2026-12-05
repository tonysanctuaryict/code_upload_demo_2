using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface ICutoverRepository
{
    Task InsertAsync(Cutover cutover, CancellationToken ct = default);
}
