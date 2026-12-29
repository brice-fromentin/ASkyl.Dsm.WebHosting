using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Askyl.Dsm.WebHosting.Tests.Ui;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;

namespace Askyl.Dsm.WebHosting.Tests.Packaging;

/// <summary>
/// Runs the package's real alias in a real nginx, in front of a listener on the interface's port: what reaches the
/// interface, where <see cref="ServiceConfigurationTests"/> reads only what the file says. Skipped where no nginx is
/// installed (CI's Ubuntu runner has one) or where something already holds the interface's port.
/// </summary>
public sealed class NginxAliasTests
{
    #region Constants

    private static readonly string Alias = Path.Combine(UiSourceAuditTests.SourceRoot(), "spk-project", "package", "etc", "adwh-alias.conf");

    /// <summary>
    /// The Host a browser sends DSM, port included.
    /// </summary>
    private const string BrowserHost = "nas.example:5001";

    /// <summary>
    /// nginx's own name for the server, its $host when the browser sends no Host.
    /// </summary>
    private const string ServerName = "adwh.test";

    private const string OwnCookies = $"{ApplicationConstants.SessionCookieName}=s; {ApplicationConstants.DeviceTokenCookieName}=d; .AspNetCore.Antiforgery.dGVzdA=a";

    /// <summary>
    /// DSM's session cookies, scoped to /, and a look-alike of the interface's device cookie, interleaved with the interface's own.
    /// </summary>
    private const string MixedCookies = $"id=1; {ApplicationConstants.SessionCookieName}=s; did=2; x{ApplicationConstants.DeviceTokenCookieName}=4; {ApplicationConstants.DeviceTokenCookieName}=d; _SSID=3; .AspNetCore.Antiforgery.dGVzdA=a";

    private const string DsmCookies = "id=1; did=2; _SSID=3";

    private const string CookieHeader = "Cookie";

    private const string HostHeader = "Host";

    private const string HeaderEnd = "\r\n\r\n";

    /// <summary>
    /// The longest any step may take before the test fails rather than hang: nginx starts and answers in milliseconds.
    /// </summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private static readonly byte[] Answer = "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray();

    #endregion

    [NginxTheory]
    // The interface's three cookies only, in the filter's order, and the browser's Host, port included
    [InlineData(MixedCookies, true, OwnCookies, BrowserHost)]
    // DSM's alone: no Cookie header at all
    [InlineData(DsmCookies, true, null, BrowserHost)]
    [InlineData(null, true, null, BrowserHost)]
    // No Host from the browser, as over HTTP/3: nginx's own name, rather than none
    [InlineData(null, false, null, ServerName)]
    public async Task TheAlias_ForwardsOnlyTheInterfacesCookies_AndTheBrowsersHost(string? cookies, bool sendsHost, string? forwardedCookies, string forwardedHost)
    {
        using var interfacePort = new TcpListener(IPAddress.Loopback, WebSiteConstants.ReservedPortFirst);
        // The previous case's connection may still wait out TIME_WAIT on that port
        interfacePort.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        interfacePort.Start();
        var prefix = Directory.CreateTempSubdirectory("adwh-nginx-").FullName;
        var port = FreePort();
        var configuration = Path.Combine(prefix, "nginx.conf");
        await File.WriteAllTextAsync(configuration, Configuration(prefix, port));
        using var timeout = new CancellationTokenSource(Patience);
        using var nginx = Process.Start(new ProcessStartInfo(FindNginx()!) { ArgumentList = { "-p", prefix, "-c", configuration }, RedirectStandardError = true })!;
        var errors = nginx.StandardError.ReadToEndAsync(CancellationToken.None);

        try
        {
            await WaitUntilListeningAsync(port, nginx, errors, timeout.Token);
            var received = ReceiveOneRequestAsync(interfacePort, timeout.Token);
            var request = sendsHost
                ? $"GET /adwh/ HTTP/1.1\r\n{HostHeader}: {BrowserHost}\r\n{(cookies is null ? String.Empty : $"{CookieHeader}: {cookies}\r\n")}Connection: close{HeaderEnd}"
                : $"GET /adwh/ HTTP/1.0{HeaderEnd}";

            var response = await SendAsync(port, request, timeout.Token);
            Assert.StartsWith("HTTP/1.1 200", response, StringComparison.Ordinal);
            var headers = await received;
            string[] cookieHeaders = forwardedCookies is null ? [] : [forwardedCookies];

            Assert.Equal(cookieHeaders, headers[CookieHeader]);
            Assert.Equal([forwardedHost], headers[HostHeader]);
        }
        finally
        {
            if (!nginx.HasExited)
            {
                nginx.Kill();
            }

            await nginx.WaitForExitAsync(CancellationToken.None);
            Directory.Delete(prefix, recursive: true);
        }
    }

    /// <summary>
    /// The nginx on PATH, else in /usr/sbin, which a user's PATH may leave out; null when there is none.
    /// </summary>
    private static string? FindNginx()
        => (Environment.GetEnvironmentVariable("PATH") ?? String.Empty).Split(Path.PathSeparator)
            .Append("/usr/sbin")
            .Select(directory => Path.Combine(directory, "nginx"))
            .FirstOrDefault(File.Exists);

    /// <summary>
    /// One process, in the foreground, writing nothing outside its prefix: an unprivileged user can run it, and killing it
    /// stops it. DSM's nginx.conf defines $connection_upgrade, which the alias reads.
    /// </summary>
    private static string Configuration(string prefix, int port) => $$"""
        daemon off;
        master_process off;
        error_log stderr;
        pid {{prefix}}/nginx.pid;

        events {
        }

        http {
            access_log off;
            client_body_temp_path {{prefix}}/client_body;
            proxy_temp_path {{prefix}}/proxy;
            fastcgi_temp_path {{prefix}}/fastcgi;
            uwsgi_temp_path {{prefix}}/uwsgi;
            scgi_temp_path {{prefix}}/scgi;

            map $http_upgrade $connection_upgrade {
                default upgrade;
                "" close;
            }

            server {
                listen 127.0.0.1:{{port}};
                server_name {{ServerName}};
                include "{{Alias}}";
            }
        }
        """;

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        return port;
    }

    private static async Task WaitUntilListeningAsync(int port, Process nginx, Task<string> errors, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (nginx.HasExited)
            {
                Assert.Fail($"nginx exited {nginx.ExitCode}: {await errors}");
            }

            try
            {
                using var probe = new TcpClient();
                await probe.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(PollInterval, cancellationToken);
            }
        }
    }

    /// <summary>
    /// What the interface would receive: the headers of the one request nginx forwards, by name, answered with a 200.
    /// </summary>
    private static async Task<ILookup<string, string>> ReceiveOneRequestAsync(TcpListener interfacePort, CancellationToken cancellationToken)
    {
        using var connection = await interfacePort.AcceptTcpClientAsync(cancellationToken);
        var stream = connection.GetStream();
        var head = new StringBuilder();
        var buffer = new byte[1024];

        while (!head.ToString().Contains(HeaderEnd, StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            Assert.True(read > 0, $"nginx closed the connection mid-request: {head}");
            head.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        await stream.WriteAsync(Answer, cancellationToken);

        return head.ToString().Split("\r\n").Skip(1).Where(line => line.Contains(':'))
            .ToLookup(line => line[..line.IndexOf(':')], line => line[(line.IndexOf(':') + 1)..].Trim(), StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<string> SendAsync(int port, string request, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), cancellationToken);
        using var reader = new StreamReader(stream, Encoding.ASCII);

        return await reader.ReadToEndAsync(cancellationToken);
    }

    /// <summary>
    /// A theory that runs only where an nginx is installed and the interface's port is free.
    /// </summary>
    private sealed class NginxTheoryAttribute : TheoryAttribute
    {
        #region Constants

        private const string NoNginx = "no nginx on PATH or in /usr/sbin";

        private const string PortTaken = "the interface's port is in use";

        #endregion

        public NginxTheoryAttribute()
        {
            if (FindNginx() is null)
            {
                Skip = NoNginx;
                return;
            }

            try
            {
                var listener = new TcpListener(IPAddress.Loopback, WebSiteConstants.ReservedPortFirst);
                listener.Start();
                listener.Stop();
            }
            catch (SocketException)
            {
                Skip = PortTaken;
            }
        }
    }
}
