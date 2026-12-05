using MyDebit.PaynetGateway.Options;

namespace MyDebit.PaynetGateway.Tcp;

/// <summary>
/// Everything one <see cref="PaynetLink"/> needs. <see cref="IsServer"/> selects between the
/// inbound listener and the outbound dialler; the rest of the link behaves identically.
/// </summary>
public sealed record PaynetLinkSettings(
    string Name,
    bool IsServer,
    string Host,
    int Port,
    int TimeoutMs,
    bool LogNetworkManagementHex,
    bool LogAllIsoTraffic,
    int ReconnectIntervalSeconds,
    bool RequiresLogon,
    PaynetTlsOptions Tls)
{
    /// <summary>Inbound listener — Host/Port are the bind address. Never sends a logon (PayNet sends one to us).</summary>
    public static PaynetLinkSettings ForServer(PaynetGatewayOptions o) => new(
        Name:                     "Server",
        IsServer:                 true,
        Host:                     o.Host,
        Port:                     o.Port,
        TimeoutMs:                o.TimeoutMs,
        LogNetworkManagementHex:  o.LogNetworkManagementHex,
        LogAllIsoTraffic:         o.LogAllIsoTraffic,
        ReconnectIntervalSeconds: o.ReconnectIntervalSeconds,
        RequiresLogon:            false,
        Tls:                      o.ServerTls);

    /// <summary>Outbound dialler — Host/Port are PayNet's endpoint.</summary>
    public static PaynetLinkSettings ForClient(PaynetGatewayOptions o) => new(
        Name:                     "Client",
        IsServer:                 false,
        Host:                     o.Client.Host,
        Port:                     o.Client.Port,
        TimeoutMs:                o.TimeoutMs,
        LogNetworkManagementHex:  o.LogNetworkManagementHex,
        LogAllIsoTraffic:         o.LogAllIsoTraffic,
        ReconnectIntervalSeconds: o.Client.ReconnectIntervalSeconds,
        RequiresLogon:            o.Client.Logon.Enabled,
        Tls:                      o.Client.Tls);
}
