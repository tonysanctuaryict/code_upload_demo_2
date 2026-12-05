using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface IMerchantRepository
{
    Task<Merchant?> GetByCodeAsync(string merchantCode);
    Task<Merchant?> GetByIdAsync(int id);
}
