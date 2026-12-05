using MyDebit.Domain.Entities;

namespace MyDebit.Domain.Interfaces;

public interface ITerminalRepository
{
    /// <summary>
    /// Returns the terminal matching the given terminalId and merchantId, or null if not found.
    /// </summary>
    Task<Terminal?> GetByTerminalIdAndMerchantAsync(string terminalId, int merchantId);
}
