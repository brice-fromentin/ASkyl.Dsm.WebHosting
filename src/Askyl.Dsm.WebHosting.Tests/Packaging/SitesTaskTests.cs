using System.Diagnostics;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Tests.Ui;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Services;

namespace Askyl.Dsm.WebHosting.Tests.Packaging;

/// <summary>
/// What DSM runs as root: the script the task of the package's wizard names, against folders of its own, an id that knows
/// two accounts and a systemctl that only writes down what it is asked.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class SitesTaskTests : IDisposable
{
    #region Constants

    private const string ScriptName = "start-sites.sh";

    private const string Template = "adwh-site@.service";

    private const string Account = "adwh-blog-1a2b";

    private static readonly string Project = Path.Combine(UiSourceAuditTests.SourceRoot(), "spk-project");

    private static readonly string Script = File.ReadAllText(Path.Combine(Project, "scripts", ScriptName));

    private static readonly string Unit = File.ReadAllText(Path.Combine(Project, "scripts", Template));

    #endregion

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    private string Units => Path.Combine(_root.FullName, "units");

    private string Asked => Path.Combine(_root.FullName, "asked");

    private string Running => Path.Combine(_root.FullName, "running");

    public SitesTaskTests()
    {
        Directory.CreateDirectory(Units);
        Directory.CreateDirectory(Path.Combine(_root.FullName, "var", "sites"));
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_root.FullName, "scripts")).FullName, Template), Unit);
        File.WriteAllText(Running, String.Empty);
        WriteTool("systemctl", $"if [ \"$1\" = list-units ]; then cat '{Running}'; else echo \"$*\" >> '{Asked}'; fi");
        WriteTool("id", $"[ \"$1\" = {Account} ] || [ \"$1\" = adwh-shop-3c4d ]");
    }

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task EachSitesKeeper_IsHandedToSystemd_AsTheSitesAccount()
    {
        CreateFolder(Account);
        CreateFolder("adwh-shop-3c4d");

        Assert.Equal(0, await RunAsync());

        Assert.Equal(Unit, File.ReadAllText(Path.Combine(Units, Template)));
        Assert.Equal(["daemon-reload", $"start --no-block adwh-site@{Account}.service", "start --no-block adwh-site@adwh-shop-3c4d.service"], File.ReadLines(Asked));
    }

    [Fact]
    public void TheKeeper_RunsAsTheSitesAccount_AndOutlivesThePackage()
    {
        Assert.Contains("\nUser=%i\n", Unit, StringComparison.Ordinal);
        Assert.Matches($"\nExecStart=/usr/bin/env -i PATH=\\S+ /bin/bash {ApplicationConstants.PackageDirectory}/target/bin/site.sh {ApplicationConstants.PackageDirectory}/var/sites/%i\n", Unit);
        // A NAS that shuts down stops the package first, whose unit DSM names so: systemd kills a site at once (measured)
        Assert.Contains($"\nBefore=pkgctl-{Path.GetFileName(ApplicationConstants.PackageDirectory)}.service\n", Unit, StringComparison.Ordinal);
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

        Assert.Equal(["daemon-reload"], File.ReadLines(Asked));
    }

    [Fact]
    public async Task ADeletedSite_IsEnded_WhateverItsCodeDidToItsKeeper()
    {
        CreateFolder(Account);
        // As systemctl prints them
        File.WriteAllLines(Running, new[] { Account, "adwh-gone-5e6f" }.Select(account => $"adwh-site@{account}.service loaded active running ASkyl DSM Web Hosting, {account}"));

        Assert.Equal(0, await RunAsync());

        Assert.Equal(["daemon-reload", $"start --no-block adwh-site@{Account}.service", "stop --no-block adwh-site@adwh-gone-5e6f.service", "kill --signal=KILL adwh-site@adwh-gone-5e6f.service"], File.ReadLines(Asked));
    }

    [Fact]
    public void TheTask_IsTheOneTheApplicationAsksFor_AndRunsThePackagesScript()
    {
        var build = File.ReadAllText(Path.Combine(UiSourceAuditTests.SourceRoot(), "scripts", "build-spk.sh"));

        Assert.Contains($"\nreadonly SITES_TASK_NAME=\"{ApplicationConstants.SitesTaskName}\"\n", build, StringComparison.Ordinal);
        Assert.Contains($"\npackage={ApplicationConstants.PackageDirectory}\n", Script, StringComparison.Ordinal);
        Assert.Contains($"/var/sites/{SiteAccountService.AccountPrefix}*;", Script.Replace("\"", String.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains($"\n    operation: \"/bin/sh {ApplicationConstants.PackageDirectory}/scripts/{ScriptName}\"\n", File.ReadAllText(Path.Combine(Project, "wizard", "steps.jq")), StringComparison.Ordinal);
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
        var script = Path.Combine(_root.FullName, "scripts", ScriptName);
        await File.WriteAllTextAsync(script, Script
            .Replace(ApplicationConstants.PackageDirectory, _root.FullName, StringComparison.Ordinal)
            .Replace("/run/systemd/system", Units, StringComparison.Ordinal));
        var start = new ProcessStartInfo("/bin/sh", [script]) { WorkingDirectory = _root.FullName };
        start.Environment["PATH"] = $"{Path.Combine(_root.FullName, "tools")}:{Environment.GetEnvironmentVariable("PATH")}";

        using var process = Process.Start(start)!;
        await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token);

        return process.ExitCode;
    }

    #endregion
}
