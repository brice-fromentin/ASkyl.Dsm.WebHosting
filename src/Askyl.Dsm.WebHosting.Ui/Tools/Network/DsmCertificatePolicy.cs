using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Network;

/// <summary>
/// The one certificate policy for reaching DSM: default validation, plus a loopback IP literal whose port a root-owned
/// listener holds and, for local debugging, the certificate pinned by ADWH_DSM_CERT_SHA256.
/// </summary>
/// <remarks>
/// Loopback never leaves the machine (no proxy), an IP literal escapes name resolution, and an unprivileged process cannot
/// pass for a root-owned listener; a name, even <c>localhost</c>, is never relaxed. Another root-owned listener on a stale
/// port passes, but gets a password only if it answers SYNO.API.Info as DSM. The probe runs after the TCP connect: a small
/// time-of-check window remains, which <c>SocketsHttpHandler.ConnectCallback</c> could close.
/// </remarks>
public sealed class DsmCertificatePolicy(IRootListenerProbe probe, IConfiguration configuration)
{
    #region Constants

    /// <summary>
    /// Local debugging only: SHA-256 (64 hex digits, no colons) of a DSM certificate the machine does not trust.
    /// </summary>
    internal const string DsmCertificateSha256EnvironmentVariable = "ADWH_DSM_CERT_SHA256";

    #endregion

    readonly string? _pinnedSha256 = configuration[DsmCertificateSha256EnvironmentVariable];

    public bool Accepts(Uri? uri, X509Certificate? certificate, SslPolicyErrors errors) => Accepts(uri?.Host, uri?.Port ?? 0, certificate, errors);

    public bool Accepts(string? host, int port, X509Certificate? certificate, SslPolicyErrors errors)
        => errors == SslPolicyErrors.None || IsPinned(certificate) || (IPAddress.TryParse(host?.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address) && probe.IsRootListening(address, port));

    /// <summary>
    /// DSM's HTTP handler: no proxy, which would read the login body, and no redirect, which would send it elsewhere.
    /// </summary>
    public HttpClientHandler CreateHandler() => new()
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        // Every call carries its own browser's cookies: a container would keep DSM's session and device cookies from the
        // last login and send them with every other browser's calls, as it did until 0.8.6
        UseCookies = false,
        ServerCertificateCustomValidationCallback = (request, certificate, _, errors) => Accepts(request.RequestUri, certificate, errors)
    };

    // The certificate itself is checked, so no name, issuer or date can stand in for it; no pin matches nothing
    bool IsPinned(X509Certificate? certificate)
        => certificate is not null && String.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256), _pinnedSha256, StringComparison.OrdinalIgnoreCase);
}
