using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Askyl.Dsm.WebHosting.Tools.Network;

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

    /// <summary>
    /// Reserved for documentation (RFC 5737): no machine has it, and nothing is ever sent to it.
    /// </summary>
    private const string DocumentationAddress = "192.0.2.1";

    private const int DiscardPort = 9;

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

    /// <summary>
    /// As <see cref="CreateHandler"/>, but calling from the NAS's own network address. DSM tells its callers apart by that
    /// address: a session opened from 127.0.0.1 may not create accounts (measured on DSM 7.2.2). The destination is the
    /// same, and judged the same way.
    /// </summary>
    public SocketsHttpHandler CreateHandlerFromNetwork() => new()
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false,
        // One sign-in, one connection: the NAS's address can change between two
        PooledConnectionLifetime = TimeSpan.Zero,
        ConnectCallback = async (context, cancellationToken) =>
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

            try
            {
                socket.Bind(new IPEndPoint(FindNetworkAddress(), 0));
                await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);

                // Here rather than in SslOptions, whose callback is not told the port it reached
                var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
                var tls = new SslStream(new NetworkStream(socket, ownsSocket: true));
                await tls.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions { TargetHost = host, RemoteCertificateValidationCallback = (_, certificate, _, errors) => Accepts(host, port, certificate, errors) },
                    cancellationToken);

                return tls;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    };

    /// <summary>
    /// The address this machine would use to reach the network: connecting a UDP socket picks it and sends nothing.
    /// </summary>
    private static IPAddress FindNetworkAddress()
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        probe.Connect(IPAddress.Parse(DocumentationAddress), DiscardPort);

        return ((IPEndPoint)probe.LocalEndPoint!).Address;
    }

    // The certificate itself is checked, so no name, issuer or date can stand in for it; no pin matches nothing
    bool IsPinned(X509Certificate? certificate)
        => certificate is not null && String.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256), _pinnedSha256, StringComparison.OrdinalIgnoreCase);
}
