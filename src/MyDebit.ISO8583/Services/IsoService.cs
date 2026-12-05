using System.Text.Json;
using MyDebit.ISO8583.Models;

namespace MyDebit.ISO8583.Services;

/// <summary>
/// Simplified ISO8583 engine.
/// Format 0200: "0200|{STAN}|{AMOUNT}|{PAN}|{EXPIRY}|{REFERENCE}|{TERMINALID}|{MERCHANTCODE}|{CURRENCY}"
/// Format 0210: "0210|{STAN}|{RESPONSECODE}[|{APPROVALCODE}]"
/// Sensitive field positions: DE2_PAN=3, DE14_Expiry=4 (0200); DE14_Expiry=3 (0400)
/// </summary>
public class IsoService : IIsoService
{
    private const char Separator = '|';

    public (string IsoPayload, string ParsedJson) Build0200(Iso0200 message)
    {
        var isoPayload = string.Join(Separator,
            message.MTI,
            message.DE11_Stan,
            message.DE4_Amount,
            message.DE2_PAN,
            message.DE14_Expiry,
            message.DE37_Reference,
            message.DE41_TerminalId,
            message.DE42_MerchantCode,
            message.DE49_Currency);

        var fields = new Dictionary<string, string>
        {
            ["MTI"]            = message.MTI,
            ["DE2_PAN"]        = message.DE2_PAN,
            ["DE4_Amount"]     = message.DE4_Amount,
            ["DE11_Stan"]      = message.DE11_Stan,
            ["DE14_Expiry"]    = message.DE14_Expiry,
            ["DE37_Reference"] = message.DE37_Reference,
            ["DE41_Terminal"]  = message.DE41_TerminalId,
            ["DE42_Merchant"]  = message.DE42_MerchantCode,
            ["DE49_Currency"]  = message.DE49_Currency,
        };

        var parsedJson = JsonSerializer.Serialize(fields);

        return (isoPayload, parsedJson);
    }

    public Iso0210 Parse0210(string isoPayload)
    {
        var parts = isoPayload.Split(Separator);

        // Expected: "0210|{STAN}|{RESPONSECODE}" or "0210|{STAN}|{RESPONSECODE}|{APPROVALCODE}"
        if (parts.Length < 3)
            throw new FormatException($"Invalid 0210 payload: '{isoPayload}'");

        return new Iso0210
        {
            MTI = parts[0],
            DE11_Stan = parts[1],
            DE39_ResponseCode = parts[2],
            DE38_ApprovalCode = parts.Length > 3 ? parts[3] : null
        };
    }

    public (string IsoPayload, string ParsedJson) Build0400(Iso0400 message)
    {
        var isoPayload = string.Join(Separator,
            message.MTI,
            message.DE11_Stan,
            message.DE4_Amount,
            message.DE14_Expiry,
            message.DE37_Reference,
            message.DE38_OriginalApprovalCode,
            message.DE41_TerminalId,
            message.DE42_MerchantCode,
            message.DE49_Currency,
            message.DE90_OriginalData);

        var fields = new Dictionary<string, string>
        {
            ["MTI"]                    = message.MTI,
            ["DE4_Amount"]             = message.DE4_Amount,
            ["DE11_Stan"]              = message.DE11_Stan,
            ["DE14_Expiry"]            = message.DE14_Expiry,
            ["DE37_Reference"]         = message.DE37_Reference,
            ["DE38_OriginalApproval"]  = message.DE38_OriginalApprovalCode,
            ["DE41_Terminal"]          = message.DE41_TerminalId,
            ["DE42_Merchant"]          = message.DE42_MerchantCode,
            ["DE49_Currency"]          = message.DE49_Currency,
            ["DE90_OriginalData"]      = message.DE90_OriginalData,
        };

        return (isoPayload, JsonSerializer.Serialize(fields));
    }

    public Iso0410 Parse0410(string isoPayload)
    {
        var parts = isoPayload.Split(Separator);

        // Expected: "0410|{STAN}|{RESPONSECODE}[|{APPROVALCODE}]"
        if (parts.Length < 3)
            throw new FormatException($"Invalid 0410 payload: '{isoPayload}'");

        return new Iso0410
        {
            MTI               = parts[0],
            DE11_Stan         = parts[1],
            DE39_ResponseCode = parts[2],
            DE38_ApprovalCode = parts.Length > 3 ? parts[3] : null
        };
    }

    public string ScrubSensitiveFields(string isoPayload)
    {
        // Field positions by MTI:
        //   0200: 0=MTI, 1=STAN, 2=AMOUNT, 3=PAN, 4=EXPIRY, ...
        //   0400: 0=MTI, 1=STAN, 2=AMOUNT, 3=EXPIRY, ...  (no PAN)
        var parts = isoPayload.Split(Separator);
        if (parts.Length == 0) return isoPayload;

        var mti = parts[0];
        if (mti is "0200" or "0201")
        {
            if (parts.Length > 3) parts[3] = "****"; // DE2 PAN
            if (parts.Length > 4) parts[4] = "****"; // DE14 Expiry
        }
        else if (mti is "0400" or "0401")
        {
            if (parts.Length > 3) parts[3] = "****"; // DE14 Expiry
        }

        return string.Join(Separator, parts);
    }
}
