using Microsoft.Extensions.Options;
using MyDebit.Contracts.Events;
using MyDebit.PaynetGateway.Options;
using MyDebit.PaynetIso8583;

namespace MyDebit.PaynetGateway.Mapping;

/// <summary>
/// Maps a <see cref="IsoRequestEvent"/> (pipe-delimited, PAN scrubbed) plus
/// decrypted PAN and Expiry into a binary-ready <see cref="Iso8583Message"/> for 0200.
///
/// Expected IsoPayload format (positions after splitting on '|'):
///   [0] MTI       = "0200"
///   [1] STAN      = 6-digit string
///   [2] Amount    = 12-digit cent value
///   [3] PAN       = "****" (scrubbed)
///   [4] Expiry    = "****" (scrubbed)
///   [5] Reference = order reference (up to 12 chars for RRN)
///   [6] TerminalId
///   [7] MerchantCode
///   [8] Currency  = ISO 4217 numeric (e.g. "458")
/// </summary>
public class IsoPayloadMapper
{
    private const char Separator = '|';
    private const int ExpectedParts = 9;

    private readonly PaynetGatewayOptions _options;

    public IsoPayloadMapper(IOptions<PaynetGatewayOptions> options)
    {
        _options = options.Value;
    }

    public Iso8583Message MapTo0200(
        IsoRequestEvent evt,
        string pan,
        string expiry,
        string? track2Data         = null,
        string? merchantNameLocation = null)
    {
        var parts = evt.IsoPayload.Split(Separator);

        if (parts.Length < ExpectedParts)
            throw new FormatException(
                $"IsoPayload has {parts.Length} parts, expected {ExpectedParts}. " +
                $"Payload: '{evt.IsoPayload}'");

        var amount    = parts[2];
        var reference = parts[5];
        var terminal  = parts[6];
        var merchant  = parts[7];
        var currency  = parts[8];

        // Malaysia time for every date/time field. Spec P-7 requires the DE7 transmission
        // timestamp "in Malaysia time (i.e. GMT + 8)", the same zone as the DE12/13/17 local fields.
        var localNow = DateTime.UtcNow.AddHours(_options.TimeZoneOffsetHours);

        var msg = new Iso8583Message { Mti = "0200" };

        msg.Set(2,  pan);                                           // DE2  PAN (real, decrypted)
        msg.Set(3,  "000000");                                      // DE3  Processing Code: standard debit purchase
        msg.Set(4,  amount);                                        // DE4  Amount, Transaction (12-digit cents)
        msg.Set(7,  localNow.ToString("MMddHHmmss"));               // DE7  Transmission Date/Time (MYT, MMDDhhmmss)
        msg.Set(11, evt.Stan);                                      // DE11 STAN
        msg.Set(12, localNow.ToString("HHmmss"));                   // DE12 Local Transaction Time (hhmmss)
        msg.Set(13, localNow.ToString("MMdd"));                     // DE13 Local Transaction Date (MMDD)
        msg.Set(14, expiry);                                        // DE14 Date Expiration YYMM (real, decrypted)
        msg.Set(17, localNow.ToString("MMdd"));                     // DE17 Capture Date (MMDD)
        msg.Set(18, _options.DefaultMcc);                           // DE18 Merchant Category Code
        msg.Set(22, _options.PosEntryMode);                         // DE22 POS Entry Mode
        msg.Set(23, "000");                                         // DE23 Card Sequence Number
        msg.Set(25, "00");                                          // DE25 POS Condition Code: Normal
        msg.Set(32, _options.AcquiringInstitutionId.PadLeft(11, '0')); // DE32 Acquiring Institution ID — LL always "11", right-zero-padded to 11

        // DE35 Track 2: use merchant-supplied if decrypted, otherwise construct from PAN+expiry
        msg.Set(35, track2Data ?? BuildTrack2(pan, expiry));        // DE35 Track 2 Data

        msg.Set(37, reference);                                     // DE37 Retrieval Reference Number
        msg.Set(41, terminal);                                      // DE41 Terminal ID (padded to 16)
        msg.Set(42, merchant);                                      // DE42 Merchant ID (padded to 15)

        // DE43: use per-request override, then fall back to gateway config
        var nameLocation = merchantNameLocation ?? _options.DefaultMerchantName;
        msg.Set(43, nameLocation);                                  // DE43 Merchant Name/Location (padded to 40)

        msg.Set(49, currency);                                      // DE49 Currency Code

        if (!string.IsNullOrEmpty(_options.TerminalAcquirerData))
        {
            // DE60: LLL=016 (3-digit) + exactly 16 data chars = 19 total per PayNet spec
            var td = _options.TerminalAcquirerData;
            var td16 = (td.Length >= 16 ? td[..16] : td.PadRight(16));
            msg.Set(60, td16);                                      // DE60 Terminal/Acquirer Data
        }

        // DE125/S-125 Settlement Data (mandatory per PayNet spec):
        //   Services="P " (Proprietary Debit), Originator="BICI", Destination="B24 ", Flags="10"
        msg.Set(125, "P BICIB24 10");

        return msg;
    }

    /// <summary>
    /// Maps a pipe-delimited 0400 reversal IsoRequestEvent to a binary-ready Iso8583Message.
    ///
    /// Expected IsoPayload format (positions after splitting on '|'):
    ///   [0] MTI       = "0400"
    ///   [1] STAN      = 6-digit string
    ///   [2] Amount    = F2 decimal (e.g. "100.00") — converted to 12-digit cents
    ///   [3] Expiry    = YYMM (e.g. "9912" — dummy for reversals)
    ///   [4] Reference = retrieval reference number (reversal number)
    ///   [5] OrigApprovalCode
    ///   [6] TerminalId
    ///   [7] MerchantCode
    ///   [8] Currency  = ISO 4217 numeric (e.g. "458")
    ///   [9] OriginalData = "0200{origStan}" — 10-char concatenated string
    /// </summary>
    public Iso8583Message MapTo0400(IsoRequestEvent evt)
    {
        var parts = evt.IsoPayload.Split(Separator);

        if (parts.Length < 10)
            throw new FormatException(
                $"0400 IsoPayload has {parts.Length} parts, expected 10. " +
                $"Payload: '{evt.IsoPayload}'");

        var stan             = parts[1];
        var amount           = parts[2];
        var expiry           = parts[3];
        var reference        = parts[4];
        var origApprovalCode = parts[5];
        var terminal         = parts[6];
        var merchant         = parts[7];
        var currency         = parts[8];
        var origData         = parts[9]; // "0200{origStan}" — 10-char concatenated

        // Amount is in F2 decimal format (e.g. "100.00") — convert to 12-digit cents
        var amountCents = ((long)(decimal.Parse(amount) * 100)).ToString("D12");

        // DE90 Original Data Elements: N42 = MTI(4)+STAN(6)+Date(4)+Time(6)+AcqInstId(11)+FwdInstId(11)
        // origData is stored as "0200{origStan}" — 10-char concatenated string, no separator
        var origMti  = origData.Length >= 4  ? origData[..4]  : "0200";
        var origStan = origData.Length >= 10 ? origData[4..10] : "000000";
        var de90     = $"{origMti}{origStan}{new string('0', 32)}"; // 4+6+32=42 = N42

        var localNow = DateTime.UtcNow.AddHours(_options.TimeZoneOffsetHours);

        var msg = new Iso8583Message { Mti = "0400" };

        msg.Set(3,   "200000");                              // DE3  Processing Code: reversal
        msg.Set(4,   amountCents);                           // DE4  Amount in 12-digit cents
        msg.Set(7,   localNow.ToString("MMddHHmmss"));       // DE7  Transmission Date/Time (MYT per spec P-7)
        msg.Set(11,  stan);                                  // DE11 STAN
        msg.Set(12,  localNow.ToString("HHmmss"));           // DE12 Local Transaction Time
        msg.Set(13,  localNow.ToString("MMdd"));             // DE13 Local Transaction Date
        msg.Set(14,  expiry);                                // DE14 Expiry (YYMM)
        msg.Set(37,  reference);                             // DE37 Retrieval Reference Number
        msg.Set(38,  origApprovalCode);                      // DE38 Original Approval Code
        msg.Set(39,  "00");                                  // DE39 Reversal reason code
        msg.Set(41,  terminal);                              // DE41 Terminal ID
        msg.Set(42,  merchant);                              // DE42 Merchant ID
        msg.Set(43,  _options.DefaultMerchantName);          // DE43 Merchant Name/Location
        msg.Set(49,  currency);                              // DE49 Currency Code
        msg.Set(90,  de90);                                  // DE90 Original Data Elements (N42)
        msg.Set(125, "P BICIB24 10");                        // S-125 Settlement Data

        return msg;
    }

    /// <summary>
    /// Constructs Track 2 equivalent data for CNP authorisation.
    /// Format: {PAN}={YYMM}{ServiceCode}{DiscretionaryData}
    /// Service code 201 = international, PIN required (standard MY debit).
    /// </summary>
    private static string BuildTrack2(string pan, string expiryYymm)
    {
        var base2 = $"{pan}={expiryYymm}201";
        var discLen = 37 - base2.Length;
        var track2  = base2 + (discLen > 0 ? new string('0', discLen) : string.Empty);
        return track2.Length > 37 ? track2[..37] : track2;
    }
}
