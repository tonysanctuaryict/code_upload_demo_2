using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface INetworkKeyRepository
{
    Task InsertAsync(NetworkKey key, CancellationToken ct = default);
}
