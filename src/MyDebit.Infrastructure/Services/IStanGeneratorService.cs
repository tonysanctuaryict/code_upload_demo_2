namespace MyDebit.Infrastructure.Services;

/// <summary>
/// Generates a unique 6-digit STAN (Systems Trace Audit Number) for ISO 8583 messages.
/// </summary>
public interface IStanGeneratorService
{
    /// <summary>
    /// Returns the next available STAN as a zero-padded 6-digit string (e.g. "000042").
    /// Values cycle from 000001 to 999999 and reset daily.
    /// </summary>
    Task<string> GenerateAsync(CancellationToken ct = default);
}
