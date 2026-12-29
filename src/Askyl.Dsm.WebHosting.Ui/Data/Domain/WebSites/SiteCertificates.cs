namespace Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;

/// <summary>
/// One of DSM's certificates as the site dialog offers it: <paramref name="Name"/> is the name it was issued to, then its
/// description in DSM if it has one; <paramref name="ValidTill"/> in UTC, null when DSM's date could not be read.
/// </summary>
public sealed record DsmCertificate(string Id, string Name, DateTime? ValidTill, bool IsDefault);

/// <summary>
/// DSM's certificates, and the one its reverse-proxy rule is bound to; null without an HTTPS rule.
/// </summary>
public sealed record SiteCertificates(IReadOnlyList<DsmCertificate> Certificates, string? BoundId);
