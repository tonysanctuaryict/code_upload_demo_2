using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface IEventOutboxRepository
{
    Task<long> InsertAsync(EventOutbox outbox);
    Task<IEnumerable<EventOutbox>> GetPendingAsync(int batchSize = 50);
    Task MarkPublishedAsync(long id);
    Task MarkFailedAsync(long id);
    Task IncrementRetryAsync(long id);
}
