using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface IIdempotencyKeyRepository
{
    Task<IdempotencyKey?> GetAsync(string key, string merchantId);
    Task InsertAsync(IdempotencyKey entry);
    Task UpdateResponseAsync(long id, string responseJson);
}
