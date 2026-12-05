using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MyDebit.Infrastructure.Data;

/// <summary>
/// Executes SELECT 1 against MySQL to verify database connectivity.
/// Tagged "ready" — used for readiness probes.
/// </summary>
public class MySqlHealthCheck : IHealthCheck
{
    private readonly IDbConnectionFactory _db;

    public MySqlHealthCheck(IDbConnectionFactory db) => _db = db;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var conn = _db.CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1";
            await Task.Run(() => cmd.ExecuteScalar(), cancellationToken);
            return HealthCheckResult.Healthy("MySQL is reachable.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("MySQL connection failed.", ex);
        }
    }
}
