namespace MyDebit.PaynetIso8583;

/// <summary>
/// PayNet MyDebit ISO 8583 field schema — primary bitmap data elements.
/// Source: PayNet MyDebit ISO8583 Interface Spec v5.0.0, pages 34-35 (Non-Bank Participants).
/// </summary>
public static class PaynetFieldSchema
{
    public static readonly IReadOnlyDictionary<int, Iso8583FieldDef> Fields =
        new Dictionary<int, Iso8583FieldDef>
        {
            // DE 2 — Primary Account Number (PAN), LLVar max 19
            [2]  = new(2,  "Primary Account Number (PAN)",             FieldType.LLVar,  19, FieldFormat.Numeric),

            // DE 3 — Processing Code, Fixed 6 ("000000"=purchase, "200000"=reversal)
            [3]  = new(3,  "Processing Code",                          FieldType.Fixed,   6, FieldFormat.Numeric),

            // DE 4 — Amount, Transaction (cents), Fixed 12
            [4]  = new(4,  "Amount, Transaction",                      FieldType.Fixed,  12, FieldFormat.Numeric),

            // DE 7 — Transmission Date and Time (MMDDhhmmss), Fixed 10
            [7]  = new(7,  "Transmission Date and Time",               FieldType.Fixed,  10, FieldFormat.Numeric),

            // DE 11 — Systems Trace Audit Number (STAN), Fixed 6
            [11] = new(11, "Systems Trace Audit Number (STAN)",        FieldType.Fixed,   6, FieldFormat.Numeric),

            // DE 12 — Local Transaction Time (hhmmss), Fixed 6
            [12] = new(12, "Local Transaction Time",                   FieldType.Fixed,   6, FieldFormat.Numeric),

            // DE 13 — Local Transaction Date (MMDD), Fixed 4
            [13] = new(13, "Local Transaction Date",                   FieldType.Fixed,   4, FieldFormat.Numeric),

            // DE 14 — Date, Expiration (YYMM), Fixed 4
            [14] = new(14, "Date, Expiration",                         FieldType.Fixed,   4, FieldFormat.Numeric),

            // DE 15 — Settlement Date (MMDD), Fixed 4
            // Mandatory in Cutover 0800 (S-70=201) and 0500 Reconciliation;
            // business date for the processing day just ended
            [15] = new(15, "Settlement Date",                          FieldType.Fixed,   4, FieldFormat.Numeric),

            // DE 17 — Capture Date (MMDD), Fixed 4
            [17] = new(17, "Capture Date",                             FieldType.Fixed,   4, FieldFormat.Numeric),

            // DE 18 — Merchant Type / MCC, Fixed 4
            [18] = new(18, "Merchant Type (MCC)",                      FieldType.Fixed,   4, FieldFormat.Numeric),

            // DE 22 — POS Entry Mode, Fixed 3 ("010"=CNP, "261"=Contact EMV)
            [22] = new(22, "POS Entry Mode",                           FieldType.Fixed,   3, FieldFormat.Numeric),

            // DE 23 — Card Sequence Number, Fixed 3
            [23] = new(23, "Card Sequence Number",                     FieldType.Fixed,   3, FieldFormat.Numeric),

            // DE 25 — POS Condition Code, Fixed 2 ("00"=Normal)
            [25] = new(25, "POS Condition Code",                       FieldType.Fixed,   2, FieldFormat.Numeric),

            // DE 32 — Acquiring Institution Identification Code, LLVar max 11
            [32] = new(32, "Acquiring Institution ID",                 FieldType.LLVar,  11, FieldFormat.Numeric),

            // DE 35 — Track 2 Data, LLVar max 37
            [35] = new(35, "Track 2 Data",                             FieldType.LLVar,  37, FieldFormat.Alphanumeric),

            // DE 37 — Retrieval Reference Number (RRN), Fixed 12
            [37] = new(37, "Retrieval Reference Number",               FieldType.Fixed,  12, FieldFormat.Alphanumeric),

            // DE 38 — Authorization Identification Response (Approval Code), Fixed 6
            [38] = new(38, "Authorization Identification Response",    FieldType.Fixed,   6, FieldFormat.Alphanumeric),

            // DE 39 — Response Code, Fixed 2
            [39] = new(39, "Response Code",                            FieldType.Fixed,   2, FieldFormat.Alphanumeric),

            // DE 41 — Card Acceptor Terminal Identification, Fixed 16
            [41] = new(41, "Card Acceptor Terminal Identification",    FieldType.Fixed,  16, FieldFormat.Alphanumeric),

            // DE 42 — Card Acceptor Identification Code (Merchant ID), Fixed 15
            [42] = new(42, "Card Acceptor Identification Code",        FieldType.Fixed,  15, FieldFormat.Alphanumeric),

            // DE 43 — Card Acceptor Name/Location, Fixed 40
            [43] = new(43, "Card Acceptor Name/Location",              FieldType.Fixed,  40, FieldFormat.Alphanumeric),

            // DE 48 — Additional Data, LLLVar. PayNet sends it in the 0800 logon it initiates
            // ("016" + 16 data bytes = the spec's ANS 19). The data length varies by message —
            // ANS 30 and ANSB 97 elsewhere — so MaxLength is the largest the spec defines.
            [48] = new(48, "Additional Data",                          FieldType.LLLVar, 94, FieldFormat.Alphanumeric),

            // DE 49 — Currency Code, Transaction (ISO 4217 numeric e.g. 458=MYR), Fixed 3
            [49] = new(49, "Currency Code, Transaction",               FieldType.Fixed,   3, FieldFormat.Numeric),

            // DE 53 — Security Related Control Information (P-53), Fixed 16
            // Conditional on 0800/0810 when S-70=162 (New Key), and echoed on the response.
            // Structure per spec Section 5: KeyType(2) 00=PIN key 01=MAC key, KeyDirection(2)
            // 03=both incoming and outgoing, then 12 reserved bytes of zeros. Set by PayNet.
            [53] = new(53, "Security Related Control Information",     FieldType.Fixed,  16, FieldFormat.Numeric),

            // DE 60 — Terminal/Acquirer Data, LLLVar: 3-digit indicator "016" + 16 data bytes = 19 total
            [60] = new(60, "Terminal/Acquirer Data",                   FieldType.LLLVar, 16, FieldFormat.Alphanumeric),

            // DE 61 — Issuer-Category-Response Data, LLLVar: 3-digit indicator "019" + 19 data bytes = 22 total
            [61] = new(61, "Issuer-Category-Response Data",            FieldType.LLLVar, 19, FieldFormat.Alphanumeric),

            // --- Secondary bitmap fields (DE 65–128) ---

            // DE 70 — Network Management Information Code (S-70), Fixed 3 ("001"=Logon, "002"=Logoff, "201"=Cutover, "162"=NewKey, "301"=Echo)
            [70]  = new(70,  "Network Management Information Code",    FieldType.Fixed,   3, FieldFormat.Numeric),

            // DE 110 — TR-31 Key Block Data (S-110), LLLVar max 100
            // Carries PIN or MAC working key in TR-31 key block format during 0800 New Key exchange (S-70=162)
            [110] = new(110, "TR-31 Key Block Data",                   FieldType.LLLVar, 100, FieldFormat.Alphanumeric),

            // DE 120 — Key Management Check Digits (S-120), LLLVar max 6
            // Conditional for 0800/0810 when S-70=162; length indicator always "006"
            [120] = new(120, "Key Management Check Digits",            FieldType.LLLVar,   6, FieldFormat.Alphanumeric),

            // DE 123 — Cryptographic Service Message (S-123), LLLVar max 550
            // ANSI X9.17 CSM carrying dynamic key-management data on 0800/0810 when S-70 is
            // 161/162/163. Omitted only when TR-31 Key Block (S-110) is in use — PayNet UAT has
            // us as non-TR-31, so this is the field a New Key actually arrives in.
            [123] = new(123, "Cryptographic Service Message (CSM)",    FieldType.LLLVar, 550, FieldFormat.Alphanumeric),

            // DE 90 — Original Data Elements (S-90), Fixed 42
            // N42: MTI(4)+STAN(6)+LocalDate(4)+LocalTime(6)+AcqInstId(11)+FwdInstId(11)
            // Mandatory in 0420/0421 reversal requests per PayNet spec.
            [90]  = new(90,  "Original Data Elements",                  FieldType.Fixed,   42, FieldFormat.Numeric),

            // DE 125 — Settlement Data (S-125), LLLVar max 12 data bytes
            // Fixed value for MyDebit: "P BICIB24 10" (Services=P, Originator=BICI, Dest=B24, Flags=10)
            [125] = new(125, "Settlement Data",                        FieldType.LLLVar,  12, FieldFormat.Alphanumeric),

            // DE 64 — Message Authentication Code (P-64), Fixed 16
            // Present when no secondary DEs (65-127) in message. Mutually exclusive with S-128.
            [64]  = new(64,  "Message Authentication Code (P-64)",    FieldType.Fixed,   16, FieldFormat.Alphanumeric),

            // DE 128 — Message Authentication Code (S-128), Fixed 16
            // Present when any secondary DE (65-127) exists. P-64 must be OFF when S-128 is used.
            [128] = new(128, "Message Authentication Code (S-128)",   FieldType.Fixed,   16, FieldFormat.Alphanumeric),
        };
}

