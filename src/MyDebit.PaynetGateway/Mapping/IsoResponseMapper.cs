using MyDebit.PaynetIso8583;

namespace MyDebit.PaynetGateway.Mapping;

/// <summary>
/// Maps a parsed ISO 8583 response (0210, 0410, etc.) to the pipe-delimited string format
/// expected by the existing <c>iso.response</c> Kafka topic consumers.
///
/// Output format: "{MTI}|{STAN}|{RESPONSE_CODE}|{APPROVAL_CODE}"
///   MTI           = msg.Mti (e.g. "0210" for purchase, "0410" for reversal)
///   STAN          = DE11
///   RESPONSE_CODE = DE39 (e.g. "00" = approved, "96" = system error)
///   APPROVAL_CODE = DE38 (empty string if absent)
/// </summary>
public class IsoResponseMapper
{
    public string MapToIsoPayload(Iso8583Message msg)
    {
        var stan         = msg.Get(11) ?? string.Empty;
        var responseCode = msg.Get(39) ?? "96"; // default to system error if missing
        var approvalCode = msg.Get(38) ?? string.Empty;

        return $"{msg.Mti}|{stan}|{responseCode}|{approvalCode}";
    }
}
