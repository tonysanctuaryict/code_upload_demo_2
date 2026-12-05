namespace MyDebit.PaynetGateway.Options;

public class HsmOptions
{
    public string Mode               { get; set; } = "Stub";
    public string Host               { get; set; } = "localhost";
    public int    Port               { get; set; } = 1500;
    public string HeaderId           { get; set; } = "HSM1";
    public bool   TlsEnabled         { get; set; } = false;
    public string ClientCertPath     { get; set; } = "";
    public string ClientCertPassword { get; set; } = "";
    public string RootCaCertPath     { get; set; } = "";
    public string SubCaCertPath      { get; set; } = "";
    // KEK/ZMK under LMK, required by A6 ImportKey to unwrap the TR-31 New Key block.
    // Empty until the PayNet ZMK ceremony (or local KEK provisioning) provides one.
    public string KekUnderLmk        { get; set; } = "";
    public int    CommandTimeoutMs   { get; set; } = 10_000;

    // When true, every HSM command and response is logged. The response is logged verbatim; the
    // command has its long hex runs replaced by their length, because those runs are the key blobs
    // and the MAC data buffer (which carries the PAN) while everything that diagnoses a format
    // error — command code, mode flags, key type, scheme tags, delimiters — is short and survives.
    // Non-production only.
    public bool   LogCommands        { get; set; } = false;

    // One-shot switch: when true, the persisted key reference (Redis hsm:keyunderlmk) is deleted
    // at startup so the gateway starts keyless and imports the next New Key cleanly. Set via env
    // when switching KEK/ZMK, then REMOVE it — left set, every restart wipes the working key.
    public bool   ClearKeyOnStartup  { get; set; } = false;
}
