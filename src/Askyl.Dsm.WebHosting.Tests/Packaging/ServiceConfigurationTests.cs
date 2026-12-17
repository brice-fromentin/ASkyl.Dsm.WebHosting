using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Tests.Ui;

namespace Askyl.Dsm.WebHosting.Tests.Packaging;

public partial class ServiceConfigurationTests
{
    private static readonly string Package = Path.Combine(UiSourceAuditTests.SourceRoot(), "spk-project");

    [Fact]
    public void AdminUi_ListensOnLoopbackOnly_BehindNginx_OnTheReservedPort()
    {
        // On every interface, a login posted straight to the port crossed the network in clear, around nginx's TLS; on
        // another port than nginx's, /adwh answers nothing
        var functions = File.ReadAllText(Path.Combine(Package, "scripts", "common-functions.sh"));
        var script = File.ReadAllText(Path.Combine(Package, "scripts", "start-stop-status"));
        var alias = File.ReadAllText(Path.Combine(Package, "package", "etc", "adwh-alias.conf"));

        Assert.Contains($"\nADMIN_UI_PORT={WebSiteConstants.AdminUiPort}\n", functions, StringComparison.Ordinal);
        Assert.Contains("export ASPNETCORE_URLS=\"http://127.0.0.1:$ADMIN_UI_PORT\"", script, StringComparison.Ordinal);
        Assert.Contains($"proxy_pass http://127.0.0.1:{WebSiteConstants.AdminUiPort};", alias, StringComparison.Ordinal);
    }

    [Fact]
    public void Nginx_WaitsForTheAdminUi_AsLongAsTheBrowserDoes()
    {
        // At nginx's 60 s default, a site stop the browser still waits for ended in a 504 from nginx instead
        var alias = File.ReadAllText(Path.Combine(Package, "package", "etc", "adwh-alias.conf"));
        var match = ProxyReadTimeoutPattern().Match(alias);

        Assert.True(match.Success, "adwh-alias.conf sets no proxy_read_timeout");
        Assert.True(Int32.Parse(match.Groups[1].Value) >= ApplicationConstants.SiteOperationTimeoutSeconds, match.Value);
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

    [GeneratedRegex(@"^\s*proxy_read_timeout\s+(\d+)s;", RegexOptions.Multiline)]
    private static partial Regex ProxyReadTimeoutPattern();
}
