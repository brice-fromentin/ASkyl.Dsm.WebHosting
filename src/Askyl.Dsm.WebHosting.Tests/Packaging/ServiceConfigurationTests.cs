using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Tests.Ui;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Askyl.Dsm.WebHosting.Tests.Packaging;

public partial class ServiceConfigurationTests
{
    #region Constants

    private static readonly string Package = Path.Combine(UiSourceAuditTests.SourceRoot(), "spk-project");

    // HubOptions.KeepAliveInterval is null until the hub starts, so the default is named here: 15 s, per Microsoft's SignalR configuration docs
    private static readonly TimeSpan SignalRDefaultKeepAlive = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The alias's cookie filter, every line: with one of its sets emptied, the session cookie never reached the interface
    /// and nobody could sign in, while each capture, checked alone, still passed (measured).
    /// </summary>
    private const string CookieFilter = """
        set $adwh_cookie "";
        if ($http_cookie ~ "(?:^|;)[ ]*(__Host-ADWH\.Session=[^;]*)") {
            set $adwh_cookie "; $1";
        }
        if ($http_cookie ~ "(?:^|;)[ ]*(ADWH\.Device=[^;]*)") {
            set $adwh_cookie "$adwh_cookie; $1";
        }
        if ($http_cookie ~ "(?:^|;)[ ]*(\.AspNetCore\.Antiforgery\.[^=;]*=[^;]*)") {
            set $adwh_cookie "$adwh_cookie; $1";
        }
        if ($adwh_cookie ~ "^; (.*)$") {
            set $adwh_cookie $1;
        }
        """;

    /// <summary>
    /// The alias's Host, every line: the browser's, else nginx's own when the browser sends none.
    /// </summary>
    private const string HostFallback = """
        set $adwh_host $http_host;
        if ($adwh_host = "") {
            set $adwh_host $host;
        }
        """;

    #endregion

    [Fact]
    public void AdminUi_ListensOnLoopbackOnly_BehindNginx_OnTheReservedPort()
    {
        // On every interface, a login posted straight to the port crossed the network in clear, around nginx's TLS; on
        // another port than nginx's, /adwh answers nothing
        var functions = File.ReadAllText(Path.Combine(Package, "scripts", "common-functions.sh"));
        var script = File.ReadAllText(Path.Combine(Package, "scripts", "start-stop-status"));
        var alias = File.ReadAllText(Path.Combine(Package, "package", "etc", "adwh-alias.conf"));

        Assert.Contains($"\nADMIN_UI_PORT={WebSiteConstants.ReservedPortFirst}\n", functions, StringComparison.Ordinal);
        Assert.Contains("export ASPNETCORE_URLS=\"http://127.0.0.1:$ADMIN_UI_PORT\"", script, StringComparison.Ordinal);
        Assert.Contains($"proxy_pass http://127.0.0.1:{WebSiteConstants.ReservedPortFirst};", alias, StringComparison.Ordinal);
    }

    [Fact]
    public void Nginx_AsksTheAdminUiForAnUpgrade_OnlyWhenTheBrowserDoes()
    {
        // A literal "upgrade" asked for one on every request; DSM's map gives "close" when the browser asks for none
        var alias = File.ReadAllText(Path.Combine(Package, "package", "etc", "adwh-alias.conf"));

        Assert.Contains("proxy_set_header Connection $connection_upgrade;", alias, StringComparison.Ordinal);
        Assert.Contains("proxy_set_header Upgrade $http_upgrade;", alias, StringComparison.Ordinal);
        Assert.Contains("proxy_http_version 1.1;", alias, StringComparison.Ordinal);
    }

    [Fact]
    public void Nginx_ForwardsTheBrowsersHost_PortIncluded_OrItsHostWhenItSendsNone()
    {
        // The login redirect is absolute, built from Host: $host drops the port, and sent the browser to 443, where /adwh is
        // not served. Over HTTP/3, $http_host is empty: $host, without the port, beats no Host at all
        var alias = File.ReadAllText(Path.Combine(Package, "package", "etc", "adwh-alias.conf"));

        Assert.Contains(Directives(HostFallback), Directives(alias), StringComparison.Ordinal);
        Assert.Contains("proxy_set_header Host $adwh_host;", alias, StringComparison.Ordinal);
    }

    [Fact]
    public void Nginx_ForwardsOnlyTheAdminUisOwnCookies()
    {
        // DSM's session cookies are scoped to /, so the browser sends them to /adwh as well: forwarded, they reached whatever
        // held the interface's port, which a hosted site's code can take (measured on DSM 7.2.2). The antiforgery cookie's
        // name is the real host's, as the framework derives it
        using var factory = new ApplicationHostFactory();
        var antiforgery = factory.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name;
        var alias = File.ReadAllText(Path.Combine(Package, "package", "etc", "adwh-alias.conf"));
        string[] own = [$"{ApplicationConstants.SessionCookieName}=s", $"{ApplicationConstants.DeviceTokenCookieName}=d", $"{antiforgery}=a"];
        var header = String.Join("; ", ["id=1", "did=2", "_SSID=3", $"x{ApplicationConstants.DeviceTokenCookieName}=4", .. own]);
        // What each capture of the filter keeps: these patterns mean the same to nginx's PCRE and to .NET
        string[] kept = [.. CookieCapturePattern().Matches(alias).Select(m => Regex.Match(header, m.Groups[1].Value)).Where(m => m.Success).Select(m => m.Groups[1].Value)];

        Assert.Contains(Directives(CookieFilter), Directives(alias), StringComparison.Ordinal);
        Assert.Contains("proxy_set_header Cookie $adwh_cookie;", alias, StringComparison.Ordinal);
        Assert.Equal(own, kept);
    }

    [GeneratedRegex(@"^\s*if \(\$http_cookie ~ ""(.+)""\) \{$", RegexOptions.Multiline)]
    private static partial Regex CookieCapturePattern();

    /// <summary>
    /// An nginx text's directives, a line each, trimmed, without its comments and blank lines: what nginx reads, whatever
    /// the indentation.
    /// </summary>
    private static string Directives(string text)
        => String.Join('\n', text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')));

    [Fact]
    public void Nginx_ForwardsOnlyTheHeadersTheAdminUiReads()
    {
        // X-Real-IP and X-Forwarded-Host were sent and read by nothing: the forwarded headers options take only For and Proto.
        // Cookie is filtered down to the interface's own
        var alias = File.ReadAllText(Path.Combine(Package, "package", "etc", "adwh-alias.conf"));
        var headers = ProxySetHeaderPattern().Matches(alias).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal);

        Assert.Equal(["Connection", "Cookie", "Host", "Upgrade", "X-Forwarded-For", "X-Forwarded-Proto"], headers);
    }

    [GeneratedRegex(@"^\s*proxy_set_header\s+(\S+)\s", RegexOptions.Multiline)]
    private static partial Regex ProxySetHeaderPattern();

    [Fact]
    public void Nginx_KeepsAnIdleCircuitOpen_PastTheSignalRKeepAlive()
    {
        // Below the server's keep-alive, nginx closes a circuit nobody is touching
        var alias = File.ReadAllText(Path.Combine(Package, "package", "etc", "adwh-alias.conf"));
        var match = ProxyReadTimeoutPattern().Match(alias);

        Assert.True(match.Success, "adwh-alias.conf sets no proxy_read_timeout");
        Assert.True(TimeSpan.FromSeconds(Int32.Parse(match.Groups[1].Value)) > 2 * SignalRDefaultKeepAlive, match.Value);
    }

    [GeneratedRegex(@"^\s*proxy_read_timeout\s+(\d+)s;", RegexOptions.Multiline)]
    private static partial Regex ProxyReadTimeoutPattern();

    [Fact]
    public void PortConfiguration_DeclaresTheWholeRange_WithoutForwarding()
    {
        // Declared, the range is refused to any DSM reverse proxy rule listening on it, ours and the user's alike
        var services = File.ReadAllText(Path.Combine(Package, "package", "etc", "adwh.sc"));

        Assert.Contains($"dst.ports=\"{WebSiteConstants.ReservedPortFirst}:{WebSiteConstants.ReservedPortLast}/tcp\"", services, StringComparison.Ordinal);
        Assert.Contains("port_forward=\"no\"", services, StringComparison.Ordinal);
    }

    [Fact]
    public void PortCheck_LeavesOutThisPackagesOwnDeclaration()
    {
        // servicetool reports the section's name: renamed in adwh.sc alone, the package would refuse itself
        var services = File.ReadAllText(Path.Combine(Package, "package", "etc", "adwh.sc"));
        var functions = File.ReadAllText(Path.Combine(Package, "scripts", "common-functions.sh"));

        Assert.StartsWith("[adwh_http]", services, StringComparison.Ordinal);
        Assert.Contains("grep -v \"ServiceName: adwh_http$\"", functions, StringComparison.Ordinal);
    }

    [Fact]
    public void UsrLocalLinker_DeclaresOnlyRealExecutableFilesOfThePackage()
    {
        // DSM links only a real file of target: through target/runtimes, a link to var once installed, or to a link, it logs
        // success and creates nothing (DSM 7.2.2, measured), and dotnet left PATH over SSH
        using var resource = JsonDocument.Parse(File.ReadAllText(Path.Combine(Package, "conf", "resource")));
        string[] entries = [.. resource.RootElement.GetProperty("usr-local-linker").GetProperty("bin").EnumerateArray().Select(e => e.GetString()!)];

        Assert.Contains("bin/dotnet", entries);

        foreach (var entry in entries)
        {
            var file = new FileInfo(Path.Combine(Package, "package", entry));

            Assert.True(file.Exists, entry);
            Assert.Null(file.LinkTarget);
            Assert.False(entry.StartsWith("runtimes/", StringComparison.Ordinal), entry);
            Assert.True(file.UnixFileMode.HasFlag(UnixFileMode.UserExecute), entry);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task BinDotnet_ReachedThroughALink_RunsThePackagesRuntimeWithItsArguments()
    {
        // As on the NAS: /usr/local/bin/dotnet links to target/bin/dotnet, and target/runtimes links to var
        var root = Directory.CreateTempSubdirectory("adwh-bin-dotnet-").FullName;

        try
        {
            var runtimes = Directory.CreateDirectory(Path.Combine(root, "var", "runtimes")).FullName;
            var target = Directory.CreateDirectory(Path.Combine(root, "target", "bin")).Parent!.FullName;
            Directory.CreateSymbolicLink(Path.Combine(target, "runtimes"), runtimes);
            File.WriteAllText(Path.Combine(runtimes, "dotnet"), "#!/bin/sh\nprintf '%s|' \"$@\"\n");
            File.SetUnixFileMode(Path.Combine(runtimes, "dotnet"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
            File.Copy(Path.Combine(Package, "package", "bin", "dotnet"), Path.Combine(target, "bin", "dotnet"));
            var linked = File.CreateSymbolicLink(Path.Combine(root, "dotnet"), Path.Combine(target, "bin", "dotnet")).FullName;

            using var process = Process.Start(new ProcessStartInfo(linked) { ArgumentList = { "--list-runtimes", "two words" }, RedirectStandardOutput = true })!;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.Equal(0, process.ExitCode);
            Assert.Equal("--list-runtimes|two words|", output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
