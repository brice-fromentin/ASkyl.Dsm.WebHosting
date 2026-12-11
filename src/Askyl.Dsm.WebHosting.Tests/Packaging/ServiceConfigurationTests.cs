using Askyl.Dsm.WebHosting.Tests.Ui;

namespace Askyl.Dsm.WebHosting.Tests.Packaging;

public class ServiceConfigurationTests
{
    [Fact]
    public void AdminUi_ListensOnLoopbackOnly_BehindNginx()
    {
        // On every interface, a login posted straight to the port crossed the network in clear, around nginx's TLS
        var package = Path.Combine(UiSourceAuditTests.SourceRoot(), "spk-project");
        var script = File.ReadAllText(Path.Combine(package, "scripts", "start-stop-status"));
        var alias = File.ReadAllText(Path.Combine(package, "package", "etc", "adwh-alias.conf"));

        Assert.Contains("export ASPNETCORE_URLS=\"http://127.0.0.1:7120\"", script, StringComparison.Ordinal);
        Assert.Contains("proxy_pass http://127.0.0.1:7120;", alias, StringComparison.Ordinal);
    }
}
