using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface INetworkEventRepository
{
    Task InsertAsync(NetworkEvent evt, CancellationToken ct = default);
}
