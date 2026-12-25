using System.Diagnostics;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Tests.Ui;
using Askyl.Dsm.WebHosting.Ui.Services;

namespace Askyl.Dsm.WebHosting.Tests.Packaging;

/// <summary>
/// What DSM runs as root: the script of the task the package's wizard creates, against folders of its own and a systemctl
/// and an id that only write down what they are asked.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class SitesTaskTests : IDisposable
{
    #region Constants

    private static readonly string Script = File.ReadAllText(Path.Combine(UiSourceAuditTests.SourceRoot(), "spk-project", "wizard", "sites-task.sh"));

    private const string Account = "adwh-blog-1a2b";

    #endregion

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    private string Units => Path.Combine(_root.FullName, "units");

    private string Asked => Path.Combine(_root.FullName, "asked");

    public SitesTaskTests()
    {
        Directory.CreateDirectory(Units);
        Directory.CreateDirectory(Path.Combine(_root.FullName, "var", "sites"));
        WriteTool("systemctl", $"echo \"$*\" >> '{Asked}'");
        WriteTool("id", $"[ \"$1\" = {Account} ] || [ \"$1\" = adwh-shop-3c4d ]");
    }

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task EachSitesKeeper_IsHandedToSystemd_AsTheSitesAccount()
    {
        CreateFolder(Account);
        CreateFolder("adwh-shop-3c4d");

        Assert.Equal(0, await RunAsync());

        var unit = File.ReadAllText(Path.Combine(Units, $"{Account}.service"));
        Assert.Contains($"\nUser={Account}\n", unit, StringComparison.Ordinal);
        Assert.Contains($" /bin/bash {_root.FullName}/target/bin/site.sh {_root.FullName}/var/sites/{Account}\n", unit, StringComparison.Ordinal);
        // A NAS that shuts down leaves a site the longest time its administrator may give it to stop
        Assert.Contains($"\nTimeoutStopSec={WebSiteConstants.MaxProcessTimeoutSeconds}\n", unit, StringComparison.Ordinal);
        // The administrator's session is in the environment DSM runs the task with
        Assert.Contains("\nExecStart=/usr/bin/env -i PATH=", unit, StringComparison.Ordinal);
        Assert.Equal(["daemon-reload", $"start --no-block {Account}.service adwh-shop-3c4d.service"], File.ReadLines(Asked));
    }

    [Fact]
    public async Task WhatIsNoSitesFolder_StartsNothing()
    {
        // The package can write there: only an account DSM has, under the package's own prefix, may be started
        CreateFolder("root");
        CreateFolder($"{Account}.new");
        CreateFolder("adwh-gone-5e6f");
        CreateFolder("adwh-a b;touch x");
        File.WriteAllText(Path.Combine(_root.FullName, "var", "sites", "adwh-shop-3c4d"), String.Empty);

        Assert.Equal(0, await RunAsync());

        Assert.Empty(Directory.GetFileSystemEntries(Units));
        Assert.False(File.Exists(Asked));
    }

    [Fact]
    public async Task ADeletedSite_IsEnded_WhateverItsCodeDidToItsKeeper()
    {
        CreateFolder(Account);
        File.WriteAllText(Path.Combine(Units, "adwh-gone-5e6f.service"), String.Empty);
        File.WriteAllText(Path.Combine(Units, "nginx.service"), String.Empty);

        Assert.Equal(0, await RunAsync());

        Assert.Equal(["daemon-reload", $"start --no-block {Account}.service", "stop --no-block adwh-gone-5e6f.service", "kill --signal=KILL adwh-gone-5e6f.service"], File.ReadLines(Asked));
        Assert.Equal([$"{Account}.service", "nginx.service"], Directory.GetFiles(Units).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task WithoutThePackage_NothingFails()
    {
        // Uninstalled without its wizard, the package leaves the task in DSM
        Directory.Delete(Path.Combine(_root.FullName, "var"), recursive: true);

        Assert.Equal(0, await RunAsync());

        Assert.False(File.Exists(Asked));
    }

    [Fact]
    public void TheTask_IsTheOneTheApplicationAsksFor_AndDsmTakesIt()
    {
        var build = File.ReadAllText(Path.Combine(UiSourceAuditTests.SourceRoot(), "scripts", "build-spk.sh"));

        Assert.Contains($"\nreadonly SITES_TASK_NAME=\"{ApplicationConstants.SitesTaskName}\"\n", build, StringComparison.Ordinal);
        Assert.Contains($"\npackage={ApplicationConstants.PackageDirectory}\n", Script, StringComparison.Ordinal);
        Assert.Contains($"/var/sites/{SiteAccountService.AccountPrefix}*;", Script.Replace("\"", String.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        // DSM refuses it (117)
        Assert.DoesNotContain('%', Script);
    }

    #region Helpers

    private void CreateFolder(string name) => Directory.CreateDirectory(Path.Combine(_root.FullName, "var", "sites", name));

    private void WriteTool(string name, string body)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root.FullName, "tools")).FullName, name);
        File.WriteAllText(path, $"#!/bin/sh\n{body}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private async Task<int> RunAsync()
    {
        var script = Script
            .Replace(ApplicationConstants.PackageDirectory, _root.FullName, StringComparison.Ordinal)
            .Replace("/run/systemd/system", Units, StringComparison.Ordinal);
        var start = new ProcessStartInfo("/bin/sh", ["-c", script]) { WorkingDirectory = _root.FullName };
        start.Environment["PATH"] = $"{Path.Combine(_root.FullName, "tools")}:{Environment.GetEnvironmentVariable("PATH")}";

        using var process = Process.Start(start)!;
        await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token);

        return process.ExitCode;
    }

    #endregion
}
