namespace MyDebit.PaynetGateway.Options;

/// <summary>
/// Configuration for MyDebit.PaynetGateway.
/// Bound from the "PaynetGateway" section in appsettings.json.
/// </summary>
public class PaynetGatewayOptions
{
    // Inbound PayNet listener — PayNet dials in. The outbound (gateway dials PayNet) link
    // is configured separately under Client; both run at the same time.
    /// <summary>Local bind address for the PayNet listener (e.g. "0.0.0.0" for all interfaces).</summary>
    public string Host { get; set; } = "0.0.0.0";
    /// <summary>Local TCP port the gateway listens on for the inbound PayNet connection.</summary>
    public int Port { get; set; } = 45085;

    /// <summary>Milliseconds to wait for a TCP response before timing out.</summary>
    public int TimeoutMs { get; set; } = 30_000;

    /// <summary>
    /// When true, logs all ISO 8583 field values for outbound 0200 messages.
    /// DE2 (PAN) is always masked as "****" regardless of this setting.
    /// </summary>
    public bool LogIsoFields { get; set; } = false;

    /// <summary>
    /// When true, logs the full hex dump of the binary ISO 8583 message sent over TCP.
    /// WARNING: This may expose sensitive card data. Use only in non-production environments.
    /// </summary>
    public bool LogIsoHex { get; set; } = true;

    /// <summary>
    /// When true, logs the full hex (PayNet header + ISO body) of network-management traffic
    /// in both directions: inbound Logon/Logoff/New Key/Cutover/Reconciliation from PayNet, and
    /// the gateway's own outbound 0810/0830/0510 replies.
    /// WARNING: New Key messages carry a TR-31-wrapped key block — wrapped, but still sensitive
    /// cryptographic material. Use only in non-production environments.
    /// </summary>
    public bool LogNetworkManagementHex { get; set; } = false;

    /// <summary>
    /// When true, every frame the link reads or writes is dumped field by field, not just the
    /// network-management traffic LogNetworkManagementHex covers. Financial messages are otherwise
    /// invisible at the link: 0200/0400 leave through SendHandshakeAsync and 0210/0410 come back
    /// down the response channel, and neither path logs anything today.
    ///
    /// DE2 (PAN) and DE35 (Track 2) are masked in the field table, but the ASCII and HEX lines are
    /// the literal bytes and still contain them. Non-production only.
    /// </summary>
    public bool LogAllIsoTraffic { get; set; } = false;

    /// <summary>
    /// Hours added to UTC when stamping ISO 8583 date/time fields: DE7 Transmission Date and
    /// Time on every message, and DE12/DE13/DE17 on financial messages. PayNet spec P-7 —
    /// "The timestamp must be in Malaysia time (i.e. GMT + 8)" — so 8 is the correct value for
    /// the MyDebit switch; it is a setting only so a differently-zoned test host can be matched
    /// without a rebuild.
    /// </summary>
    public int TimeZoneOffsetHours { get; set; } = 8;

    // Kafka settings
    public string BootstrapServers { get; set; } = "localhost:9092";
    public string ConsumerGroupId { get; set; } = "mydebit-paynetgateway";

    // ISO 8583 field values

    /// <summary>DE32 — Acquiring Institution Identification Code (up to 11 digits).</summary>
    public string AcquiringInstitutionId { get; set; } = "00000000001";

    /// <summary>DE18 — Merchant Category Code (MCC), ISO 18245.</summary>
    public string DefaultMcc { get; set; } = "5411";

    /// <summary>DE43 — Card Acceptor Name/Location (max 40 chars, right-padded).</summary>
    public string DefaultMerchantName { get; set; } = "MYDEBIT MERCHANT         KUALA LUMPUR MY";

    /// <summary>DE22 — POS Entry Mode: "010"=CNP, "261"=Contact EMV.</summary>
    public string PosEntryMode { get; set; } = "010";

    /// <summary>DE60 — Terminal/Acquirer Data (up to 19 chars, as per spec Section 5).</summary>
    public string TerminalAcquirerData { get; set; } = string.Empty;

    /// <summary>
    /// P-48 Additional Data carried on the participant-initiated logon (0800 S-70=001) and on no
    /// other network-management message. Spec 4.3.2 makes it conditional-mandatory there — "Is used
    /// when S-70 is set to '001' for logon" — and 4.1 warns that a Participant omitting a required
    /// conditional element may have the message rejected or ignored.
    ///
    /// 16 characters; the LLLVar builder prefixes the "016" length indicator to make the ANS 19 the
    /// spec defines in Section 5 (P-48 Network Management Data): version, the two acknowledgment
    /// flags, the two stand-in flags, cutover status, encryption type, key count/length/processing,
    /// MAC type and MAC data type, then the 458 currency code. The default mirrors what PayNet UAT
    /// advertises in its own sign-on rather than the spec's literal key length of "3", because P-48
    /// describes PayNet's own configuration and the switch is the authority on it.
    /// An empty string omits P-48.
    /// </summary>
    public string LogonAdditionalData { get; set; } = "0111001112M00458";

    /// <summary>Seconds between participant-initiated 0800 Echo messages. 0 = disabled.</summary>
    public int EchoIntervalSeconds { get; set; } = 60;

    /// <summary>Seconds between reconnect checks when TCP is disconnected. 0 = disabled (lazy reconnect only).</summary>
    public int ReconnectIntervalSeconds { get; set; } = 5;

    /// <summary>Seconds to wait for PayNet Logon (0800 S-70=001) after reconnect before sending Echo.</summary>
    public int LogonWaitSeconds { get; set; } = 3;

    /// <summary>When false the inbound PayNet listener (Host/Port) is not started.</summary>
    public bool ServerEnabled { get; set; } = true;

    /// <summary>
    /// Which link carries Kafka-originated 0200/0400 and the participant-initiated echo:
    /// "Client" (gateway dials PayNet) or "Server" (PayNet dials in). The other link stays
    /// up and still handles PayNet-initiated network management on its own socket.
    /// </summary>
    public string OutboundLink { get; set; } = "Client";

    /// <summary>TLS settings for the inbound listener. Disabled by default.</summary>
    public PaynetTlsOptions ServerTls { get; set; } = new();

    /// <summary>Outbound link settings — the gateway dialling PayNet.</summary>
    public PaynetClientLinkOptions Client { get; set; } = new();
}

/// <summary>TLS 1.2 settings for one PayNet link (inbound listener or outbound client).</summary>
public class PaynetTlsOptions
{
    /// <summary>Enables TLS 1.2 on this link. When false the link is plain TCP.</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// Certificate file, relative to the working directory. A <c>.p12</c>/<c>.pfx</c> is read as
    /// PKCS#12 and carries its own key; any other extension is read as a PEM certificate and needs
    /// <see cref="KeyPath"/> set alongside it.
    /// Server link: the server certificate (required when Enabled).
    /// Client link: the client certificate for mutual TLS — PayNet UAT requires one.
    /// </summary>
    public string CertPath { get; set; } = string.Empty;

    /// <summary>
    /// PEM private key matching <see cref="CertPath"/>. Used only when CertPath is a PEM
    /// certificate; ignored for PKCS#12, which already contains the key.
    /// </summary>
    public string KeyPath { get; set; } = string.Empty;

    /// <summary>Password for <see cref="CertPath"/>. PKCS#12 only.</summary>
    public string CertPassword { get; set; } = string.Empty;

    /// <summary>Server link only: require and validate a client certificate from the peer.</summary>
    public bool RequireClientCertificate { get; set; } = false;

    /// <summary>PEM/DER CA certificate used to validate the peer chain (e.g. PayNet's root).</summary>
    public string RootCaCertPath { get; set; } = string.Empty;

    /// <summary>
    /// Allows a chain that terminates in <see cref="RootCaCertPath"/> even though that CA is not in
    /// the machine trust store. The chain root is still pinned to the configured CA's thumbprint.
    /// </summary>
    public bool AllowUnknownCertificateAuthority { get; set; } = true;

    /// <summary>Milliseconds to allow for the TLS handshake before dropping the socket.</summary>
    public int HandshakeTimeoutMs { get; set; } = 10_000;

    /// <summary>Client link only: SNI / certificate name to expect. Empty = use the dial host.</summary>
    public string TargetHost { get; set; } = string.Empty;

    /// <summary>
    /// Client link only: validate the peer's certificate against <see cref="RootCaCertPath"/>.
    /// When false the server certificate is accepted unchecked — TLS still encrypts the connection,
    /// but the peer is not authenticated, so this offers no protection against an active MITM.
    /// Leave false only until PayNet's real CA is available.
    /// </summary>
    public bool ValidateServerCertificate { get; set; } = false;
}

/// <summary>Outbound (client) PayNet link — the gateway dials PayNet.</summary>
public class PaynetClientLinkOptions
{
    /// <summary>When false the gateway never dials out; only the inbound listener runs.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>PayNet host to dial.</summary>
    public string Host { get; set; } = "103.145.217.157";

    /// <summary>PayNet port to dial.</summary>
    public int Port { get; set; } = 45085;

    /// <summary>Seconds between dial attempts while the link is down.</summary>
    public int ReconnectIntervalSeconds { get; set; } = 5;

    public PaynetTlsOptions Tls { get; set; } = new();

    public PaynetLogonOptions Logon { get; set; } = new();
}

/// <summary>Outbound logon (0800 S-70=001) sent once per client TCP session.</summary>
public class PaynetLogonOptions
{
    /// <summary>
    /// When true the gateway sends a logon after each successful connect and treats the link as
    /// not-ready until it is acknowledged. Once acknowledged it is not sent again for that TCP
    /// session; a reconnect starts a fresh session and sends a new logon.
    /// </summary>
    public bool Enabled { get; set; } = true;
}
