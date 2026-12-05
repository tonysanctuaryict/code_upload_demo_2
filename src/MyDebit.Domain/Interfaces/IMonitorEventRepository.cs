using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface IMonitorEventRepository
{
    Task InsertAsync(MonitorEvent evt, CancellationToken ct = default);
}
