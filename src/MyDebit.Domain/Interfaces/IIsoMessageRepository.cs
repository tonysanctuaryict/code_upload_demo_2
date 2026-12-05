using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface IIsoMessageRepository
{
    Task<long> InsertAsync(IsoMessage message);
    Task<IsoMessage?> GetByStanAsync(string stan, string mti);
}
