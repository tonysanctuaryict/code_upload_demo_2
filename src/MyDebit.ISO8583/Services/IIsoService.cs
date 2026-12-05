using MyDebit.ISO8583.Models;

namespace MyDebit.ISO8583.Services;

public interface IIsoService
{
    /// <summary>Builds ISO 0200 message and returns the IsoPayload string and its ParsedJson.</summary>
    (string IsoPayload, string ParsedJson) Build0200(Iso0200 message);

    /// <summary>Parses ISO 0210 response payload.</summary>
    Iso0210 Parse0210(string isoPayload);

    /// <summary>Builds ISO 0400 reversal request.</summary>
    (string IsoPayload, string ParsedJson) Build0400(Iso0400 message);

    /// <summary>Parses ISO 0410 reversal response payload.</summary>
    Iso0410 Parse0410(string isoPayload);

    /// <summary>
    /// Returns a copy of an ISO payload with sensitive fields (DE2 PAN, DE14 Expiry) replaced
    /// with '****'. Safe to publish to Kafka or persist in logs.
    /// </summary>
    string ScrubSensitiveFields(string isoPayload);
}
