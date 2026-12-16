using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Tests.Ui;

namespace Askyl.Dsm.WebHosting.Tests.Packaging;

/// <summary>
/// Runs the package's real preupgrade and postupgrade over a fake package, replacing target in between as DSM does.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed partial class UpgradeScriptsTests : IDisposable
{
    private const string UserInstalled = "9.0.22";
    private const string StaleBackup = "8.0.1";
    private const string Marker = "marker";

    /// <summary>
    /// servicetool's ServiceName: this package's section of adwh.sc, or another package's. servicetool writes one line
    /// per declaring service (measured): the probes take several names, space-separated.
    /// </summary>
    private const string ThisPackage = "adwh_http";

    private const string OtherPackage = "other_http";

    private static readonly string[] FrameworkFolders = ["host/fxr", "shared/Microsoft.NETCore.App", "shared/Microsoft.AspNetCore.App"];

    private readonly string _work = Directory.CreateTempSubdirectory("adwh-upgrade-").FullName;

    private string Target => Path.Combine(_work, "target");

    private string Var => Path.Combine(_work, "var");

    /// <summary>
    /// SYNOPKG_TEMP_LOGFILE: what Package Center shows the user when a script refuses.
    /// </summary>
    private string PackageCenterMessage => Path.Combine(_work, "package-center.txt");

    public void Dispose() => Directory.Delete(_work, true);

    [Theory]
    [InlineData("10.0.14", "10.0.15", false, false)]
    [InlineData("10.0.14", "11.0.0", true, false)]
    [InlineData("10.0.14", "10.0.14", true, false)]
    [InlineData("10.0.14", "10.0.15", false, true)]
    [InlineData("10.0.14", "11.0.0", true, true)]
    public async Task Upgrade_KeepsRuntimesInstalledFromTheApplication(string oldBundled, string newBundled, bool oldBundledKept, bool fromAPackageThatKeptItsArchives)
    {
        // The old package, its runtime extracted, plus one installed from the application
        await InstallPackageAsync(oldBundled);

        if (fromAPackageThatKeptItsArchives)
        {
            // 0.8.5 and older: no record of the bundled version, only the archives it came from
            File.Delete(BundledVersionRecord);
            WriteBundledArchives(oldBundled);
        }

        foreach (var folder in FrameworkFolders)
        {
            Directory.CreateDirectory(Path.Combine(Target, "runtimes", folder, UserInstalled));
            await File.WriteAllTextAsync(Path.Combine(Target, "runtimes", folder, UserInstalled, Marker), UserInstalled);
        }

        // Left in var by an upgrade that stopped half-way, possibly before an uninstall
        Directory.CreateDirectory(Path.Combine(Var, "upgrade-backup", "runtimes", "shared", "Microsoft.NETCore.App", StaleBackup));

        await RunScriptAsync("preupgrade");
        Directory.Delete(Target, true);
        await InstallPackageAsync(newBundled, "UPGRADE");
        await RunScriptAsync("postupgrade");

        var log = await File.ReadAllTextAsync(Path.Combine(Var, "logs", "install.log"));

        foreach (var folder in FrameworkFolders)
        {
            var runtimes = Path.Combine(Target, "runtimes", folder);

            Assert.True(File.Exists(Path.Combine(runtimes, UserInstalled, Marker)), $"{folder}/{UserInstalled} lost\n{log}");
            Assert.True(Directory.Exists(Path.Combine(runtimes, newBundled)), $"{folder}/{newBundled} missing\n{log}");
            Assert.Equal(oldBundledKept, Directory.Exists(Path.Combine(runtimes, oldBundled)));
        }

        Assert.False(Directory.Exists(Path.Combine(Target, "runtimes", "shared", "Microsoft.NETCore.App", StaleBackup)), log);
        Assert.False(Directory.Exists(Path.Combine(Var, "upgrade-backup", "runtimes")), log);
        // Each version is handled once: the install log is what a deployment review reads
        Assert.Equal(oldBundledKept ? 0 : 1, log.Split($"Dropped shared/Microsoft.NETCore.App/{oldBundled},").Length - 1);
        // Extracted twice in an upgrade, by postinst and postupgrade: the archives go once both are done
        Assert.Empty(BundledArchives());
        Assert.Equal(newBundled, (await File.ReadAllTextAsync(BundledVersionRecord)).Trim());
    }

    [Fact]
    public async Task PostInst_DropsTheBundledArchives_KeepingTheVersionAndTheApplicationsDownloads()
    {
        // Three archives of about 48 MB each stayed for as long as the package was installed, one of them used once
        var downloads = Directory.CreateDirectory(Path.Combine(Target, "runtimes", "downloads")).FullName;
        var applicationDownload = Path.Combine(downloads, "aspnetcore-runtime-9.0.23-linux-x64.tar.gz");
        await File.WriteAllTextAsync(applicationDownload, "kept");
        await File.WriteAllTextAsync(Path.Combine(downloads, "releases-10.0.json"), "{}");

        await InstallPackageAsync("10.0.16", "INSTALL");

        Assert.Empty(BundledArchives());
        Assert.False(File.Exists(Path.Combine(downloads, "releases-10.0.json")));
        Assert.True(File.Exists(applicationDownload));
        Assert.Equal("10.0.16", (await File.ReadAllTextAsync(BundledVersionRecord)).Trim());
    }

    [Fact]
    public async Task PostUpgrade_LeavesOutAnAspNetCoreVersion_WhoseRuntimeDidNotComeBack()
    {
        // Back alone, an ASP.NET Core version roll-forward picks fails every start, the interface's own included
        await InstallPackageAsync("10.0.14");

        foreach (var folder in FrameworkFolders)
        {
            Directory.CreateDirectory(Path.Combine(Target, "runtimes", folder, UserInstalled));
        }

        await RunScriptAsync("preupgrade");
        Directory.Delete(Target, true);
        await InstallPackageAsync("10.0.15", "UPGRADE");

        var netCore = Path.Combine(Target, "runtimes", "shared", "Microsoft.NETCore.App");
        File.SetUnixFileMode(netCore, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            // Root writes there anyway: the move would succeed and this test would prove nothing
            Assert.Throws<UnauthorizedAccessException>(() => Directory.CreateDirectory(Path.Combine(netCore, "probe")));
            await RunScriptAsync("postupgrade");
        }
        finally
        {
            File.SetUnixFileMode(netCore, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var log = await File.ReadAllTextAsync(Path.Combine(Var, "logs", "install.log"));

        Assert.False(Directory.Exists(Path.Combine(Target, "runtimes", "shared", "Microsoft.AspNetCore.App", UserInstalled)), log);
        Assert.True(Directory.Exists(Path.Combine(Var, "upgrade-backup", "runtimes")), log);
    }

    [Fact]
    public async Task PreUpgrade_RefusesTheUpgrade_WhenTheCopyIsIncomplete()
    {
        // A partial copy would come back as a broken runtime; refused, the upgrade leaves the old package as it was
        await InstallPackageAsync("10.0.14");
        var unreadable = Path.Combine(Target, "runtimes", "shared", "Microsoft.NETCore.App", UserInstalled, Marker);
        Directory.CreateDirectory(Path.GetDirectoryName(unreadable)!);
        await File.WriteAllTextAsync(unreadable, UserInstalled);
        File.SetUnixFileMode(unreadable, UnixFileMode.None);

        // Root reads it anyway: the copy would succeed and this test would prove nothing
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(unreadable));

        var (exitCode, output) = await RunAsync("preupgrade");

        Assert.NotEqual(0, exitCode);
        Assert.True(File.Exists(unreadable), output);
        // cp's own reason, in the log the refusal message names
        Assert.Contains(Path.Combine(UserInstalled, Marker), await File.ReadAllTextAsync(Path.Combine(Var, "logs", "install.log")), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Var, "upgrade-backup", "runtimes")), output);
    }

    [Theory]
    [InlineData("UNINSTALL", false)]
    [InlineData("UPGRADE", true)]
    public async Task PostUninst_ClearsTheUpgradeBackup_OnlyOnAnUninstall(string status, bool kept)
    {
        // Left after an uninstall, it made the next upgrade after a reinstall restore the sites removed with it
        Directory.CreateDirectory(Path.Combine(Var, "upgrade-backup", "runtimes"));
        await File.WriteAllTextAsync(Path.Combine(Var, "upgrade-backup", "websites.json"), "{}");

        var (exitCode, output) = await RunAsync("postuninst", status);

        Assert.True(exitCode == 0, output);
        Assert.Equal(kept, Directory.Exists(Path.Combine(Var, "upgrade-backup")));
    }

    [Fact]
    public async Task PostInst_KeepsTheUpgradeBackup_EvenOnAFreshInstall()
    {
        // After an upgrade whose postinst failed, the backup holds the only websites.json, and which status DSM gives a
        // repair or a reinstall is not known: only postuninst, on an uninstall, may clear it
        Directory.CreateDirectory(Path.Combine(Var, "upgrade-backup"));
        await File.WriteAllTextAsync(Path.Combine(Var, "upgrade-backup", "websites.json"), "{}");

        await InstallPackageAsync("10.0.16", "INSTALL");

        Assert.True(File.Exists(Path.Combine(Var, "upgrade-backup", "websites.json")));
    }

    [Theory]
    [InlineData(false, false, OtherPackage, true)]
    [InlineData(true, false, OtherPackage, false)]
    [InlineData(false, true, OtherPackage, false)]
    [InlineData(false, true, ThisPackage, true)]
    [InlineData(false, true, ThisPackage + " " + OtherPackage, false)]
    [InlineData(false, true, ThisPackage + "_other", false)]
    public async Task PreInst_RefusesAFreshInstall_WhileAnotherServiceHoldsTheAdminUisPort(bool listened, bool declared, string owner, bool installs)
    {
        // DSM itself lets the package install, then report running while its interface cannot bind (measured). Its own
        // declaration is no reason: a repair may run preinst while it is still there
        var (exitCode, output) = await RunAsync("preinst", "INSTALL", environment: PortProbes(listened, declared, owner));

        Assert.True(installs == (exitCode == 0), output);
        Assert.Equal(!installs, File.Exists(PackageCenterMessage) && (await File.ReadAllTextAsync(PackageCenterMessage)).Contains($"Port {WebSiteConstants.AdminUiPort}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PreInst_ReadsServicetoolsAnswer_WhateverItsExitCode()
    {
        // Under pipefail a non-zero exit would fail the pipeline that matched: measured 0 on DSM 7.2.2, unknown elsewhere
        var (exitCode, output) = await RunAsync("preinst", "INSTALL", environment: PortProbes(listened: false, declared: true, OtherPackage, servicetoolExitCode: 1));

        Assert.True(exitCode != 0, output);
        Assert.True(File.Exists(PackageCenterMessage), output);
        Assert.Contains($"Port {WebSiteConstants.AdminUiPort}", await File.ReadAllTextAsync(PackageCenterMessage), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreInst_LeavesAnUpgradeToPreUpgrade()
    {
        // preupgrade checked once the old interface stopped: here the probes would see what the upgrade replaces
        var (exitCode, output) = await RunAsync("preinst", "UPGRADE", environment: PortProbes(listened: true, declared: true, OtherPackage));

        Assert.True(exitCode == 0, output);
        Assert.False(File.Exists(PackageCenterMessage), output);
    }

    [Theory]
    [InlineData(false, false, OtherPackage, true)]
    [InlineData(true, false, OtherPackage, false)]
    [InlineData(false, true, OtherPackage, false)]
    [InlineData(false, true, ThisPackage, true)]
    [InlineData(false, true, ThisPackage + " " + OtherPackage, false)]
    [InlineData(false, true, ThisPackage + "_other", false)]
    public async Task PreUpgrade_RefusesTheUpgrade_WhileAnotherServiceHoldsTheAdminUisPort(bool listened, bool declared, string owner, bool upgrades)
    {
        // From a build before the range, this package's own .sc still declares 7120: another's declaration of 64000 counts
        await InstallPackageAsync("10.0.16");

        var (exitCode, output) = await RunAsync("preupgrade", "UPGRADE", environment: PortProbes(listened, declared, owner));

        Assert.True(upgrades == (exitCode == 0), output);
        // Refused before any copy: DSM starts the old package again, as it was
        Assert.Equal(upgrades, Directory.Exists(Path.Combine(Var, "upgrade-backup", "runtimes")));
    }

    [Fact]
    public void Stop_WaitsLongerThanTheHostGivesItsSites()
    {
        // Copied by hand into the script: raising the site maximum without it would bring the early kill back
        var script = File.ReadAllText(Path.Combine(UiSourceAuditTests.SourceRoot(), "spk-project", "scripts", "start-stop-status"));
        var match = StopTimeoutPattern().Match(script);

        Assert.True(match.Success, "STOP_TIMEOUT_SECONDS not found");
        Assert.True(Int32.Parse(match.Groups[1].Value) > WebSiteConstants.MaxProcessTimeoutSeconds + WebSiteConstants.HostShutdownMarginSeconds);
    }

    [Fact]
    public async Task Stop_WaitsForTheHostToFinish_RatherThanKillingIt()
    {
        // The host stops its sites within their own timeouts: killed after 2 s, none got its graceful shutdown
        var finished = Path.Combine(_work, "finished");
        var startInfo = new ProcessStartInfo("bash") { ArgumentList = { "-c", $"trap 'sleep 3; touch \"{finished}\"; exit 0' TERM; while true; do sleep 0.2; done" } };
        using var host = Process.Start(startInfo)!;

        try
        {
            Directory.CreateDirectory(Var);
            await File.WriteAllTextAsync(Path.Combine(Var, "admin-ui.pid"), host.Id.ToString());

            var (_, output) = await RunAsync("start-stop-status", argument: "stop");

            Assert.True(File.Exists(finished), output);
        }
        finally
        {
            if (!host.HasExited)
            {
                host.Kill();
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Start_KeepsTheApplicationLog_RotatingItPastItsLimit(bool large)
    {
        // Truncated at each start, what a failed start printed before Serilog was up was gone by the next one
        Directory.CreateDirectory(Path.Combine(Target, "admin-ui"));
        await File.WriteAllTextAsync(Path.Combine(Target, "admin-ui", "Askyl.Dsm.WebHosting.Ui.dll"), String.Empty);
        var log = Path.Combine(Var, "logs", "application.log");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        var previous = "previous start\n" + (large ? new string('x', 1048576) : String.Empty);
        await File.WriteAllTextAsync(log, previous);

        // The empty dll cannot start: the start fails, which is beside the point here
        await RunAsync("start-stop-status", argument: "start");
        WaitForStartedProcess();

        if (large)
        {
            Assert.Equal(previous, await File.ReadAllTextAsync(log + ".1"));
            Assert.DoesNotContain("previous start", await File.ReadAllTextAsync(log), StringComparison.Ordinal);
        }
        else
        {
            var kept = await File.ReadAllTextAsync(log);
            Assert.StartsWith(previous, kept, StringComparison.Ordinal);
            Assert.Contains("==== ", kept[previous.Length..], StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Start_AnInterfaceThatDiesBeforeListening_FailsAndSaysWhereToLook()
    {
        // Package Center showed it running while nothing served the interface, the reason in application.log alone
        var (exitCode, output) = await StartWithFakeDotnetAsync("exit 1");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("application.log", await File.ReadAllTextAsync(PackageCenterMessage), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Var, "admin-ui.pid")), output);
    }

    [Fact]
    public async Task Start_RecordsTheProcessBeforeWaitingForIt()
    {
        // Ended during the wait, a start without its PID file left an interface neither status nor stop could find
        var pidFile = Path.Combine(Var, "admin-ui.pid");
        var seen = Path.Combine(_work, "pid-seen");
        var (exitCode, output) = await StartWithFakeDotnetAsync($"sleep 1; [ -s \"{pidFile}\" ] && touch \"{seen}\"; exit 1");

        Assert.NotEqual(0, exitCode);
        Assert.True(File.Exists(seen), output);
        Assert.False(File.Exists(pidFile), output);
    }

    [Fact]
    public async Task Start_WhileAnotherServiceHoldsThePort_RefusesWithoutStartingAnything()
    {
        var started = Path.Combine(_work, "started");
        var (exitCode, output) = await StartWithFakeDotnetAsync($"touch \"{started}\"", PortProbes(listened: true, declared: false, OtherPackage));

        Assert.NotEqual(0, exitCode);
        Assert.False(File.Exists(started), output);
        Assert.Contains(WebSiteConstants.AdminUiPort.ToString(), await File.ReadAllTextAsync(PackageCenterMessage), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Start_AnInterfaceThatListens_StartsAndRecordsItsProcess()
    {
        // The fake interface begins to listen once started: the table the script reads appears then
        var listening = PortProbes(listened: true, declared: false, OtherPackage)["ADWH_PROC_NET_TCP"];
        var live = Path.Combine(_work, "proc-net-tcp-live");
        var probes = new Dictionary<string, string> { ["ADWH_PROC_NET_TCP"] = live };

        var (exitCode, output) = await StartWithFakeDotnetAsync($"cp \"{listening}\" \"{live}\"; exec sleep 30", probes);

        try
        {
            Assert.True(exitCode == 0, output);
            Assert.True(File.Exists(Path.Combine(Var, "admin-ui.pid")), output);
        }
        finally
        {
            KillStartedProcess();
        }
    }

    /// <summary>
    /// Runs start with a dotnet that runs <paramref name="body"/> instead of the interface.
    /// </summary>
    private async Task<(int ExitCode, string Output)> StartWithFakeDotnetAsync(string body, Dictionary<string, string>? probes = null)
    {
        Directory.CreateDirectory(Path.Combine(Target, "admin-ui"));
        await File.WriteAllTextAsync(Path.Combine(Target, "admin-ui", "Askyl.Dsm.WebHosting.Ui.dll"), String.Empty);
        var bin = Directory.CreateDirectory(Path.Combine(_work, "bin")).FullName;
        var dotnet = Path.Combine(bin, "dotnet");
        await File.WriteAllTextAsync(dotnet, $"#!/bin/bash\n{body}\n");
        File.SetUnixFileMode(dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var environment = probes ?? [];
        environment["PATH"] = $"{bin}:{Environment.GetEnvironmentVariable("PATH")}";

        return await RunAsync("start-stop-status", argument: "start", environment: environment);
    }

    private void KillStartedProcess()
    {
        var pidFile = Path.Combine(Var, "admin-ui.pid");

        if (File.Exists(pidFile))
        {
            try
            {
                using var started = Process.GetProcessById(Int32.Parse(File.ReadAllText(pidFile)));
                started.Kill();
            }
            catch (ArgumentException)
            {
                // Already gone
            }
        }
    }

    /// <summary>
    /// The dotnet process start-stop-status left running, on an empty dll: it fails at once, then its output is complete.
    /// </summary>
    private void WaitForStartedProcess()
    {
        var pidFile = Path.Combine(Var, "admin-ui.pid");

        if (!File.Exists(pidFile))
        {
            return;
        }

        try
        {
            using var started = Process.GetProcessById(Int32.Parse(File.ReadAllText(pidFile)));

            if (!started.WaitForExit(10000))
            {
                started.Kill();
            }
        }
        catch (ArgumentException)
        {
            // Already gone
        }
    }

    /// <summary>
    /// What DSM leaves in target before postinst runs, plus the runtime postinst extracts from the bundled archive.
    /// </summary>
    private async Task InstallPackageAsync(string bundled, string? status = null)
    {
        WriteBundledArchives(bundled);
        await RunScriptAsync("postinst", status);
    }

    private static readonly string[] BundledArchiveNames = ["aspnetcore-runtime-linux-x64.tar.gz", "aspnetcore-runtime-linux-arm64.tar.gz", "aspnetcore-runtime-linux-arm.tar.gz"];

    private string BundledVersionRecord => Path.Combine(Target, "runtimes", "bundled-version");

    private void WriteBundledArchives(string bundled)
    {
        var downloads = Directory.CreateDirectory(Path.Combine(Target, "runtimes", "downloads")).FullName;

        foreach (var name in BundledArchiveNames)
        {
            WriteRuntimeArchive(Path.Combine(downloads, name), bundled);
        }
    }

    private string[] BundledArchives()
        => [.. BundledArchiveNames.Where(name => File.Exists(Path.Combine(Target, "runtimes", "downloads", name)))];

    /// <summary>
    /// The layout of Microsoft's archives: entries under "./", a dotnet host postinst can run.
    /// </summary>
    private static void WriteRuntimeArchive(string path, string version)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip);

        var host = new PaxTarEntry(TarEntryType.RegularFile, "./dotnet")
        {
            DataStream = new MemoryStream("#!/bin/sh\nexit 0\n"u8.ToArray()),
            Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.OtherRead
        };

        tar.WriteEntry(host);

        foreach (var folder in FrameworkFolders)
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, $"./{folder}/{version}/"));
        }
    }

    private async Task RunScriptAsync(string script, string? status = null)
    {
        var (exitCode, output) = await RunAsync(script, status);

        Assert.True(exitCode == 0, $"{script} exited {exitCode}\n{output}");
    }

    /// <summary>
    /// What /proc/net/tcp and servicetool would say. Not listening still lists the port, established, and another port
    /// listening: only a listener on the admin UI's port counts.
    /// </summary>
    private Dictionary<string, string> PortProbes(bool listened, bool declared, string owner, int servicetoolExitCode = 0)
    {
        var table = Path.Combine(_work, "proc-net-tcp");
        var adminPort = $"{WebSiteConstants.AdminUiPort:X4}";
        File.WriteAllLines(table,
        [
            "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode",
            $"   0: 0100007F:{(listened ? adminPort : "1BD0")} 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1026        0 1 1",
            $"   1: 0100007F:{adminPort} 0100007F:D431 01 00000000:00000000 00:00000000 00000000  1026        0 2 1"
        ]);

        var tool = Path.Combine(_work, "servicetool");
        File.WriteAllText(tool, $"#!/bin/bash\nfor name in {owner}; do printf 'IsConflict: {(declared ? "true" : "false")}\\tPort: %s\\tProtocol: tcp\\tServiceName: %s\\n' \"$3\" \"$name\"; done\nexit {servicetoolExitCode}\n");
        File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        return new() { ["ADWH_PROC_NET_TCP"] = table, ["ADWH_SERVICETOOL"] = tool };
    }

    [GeneratedRegex(@"^STOP_TIMEOUT_SECONDS=(\d+)$", RegexOptions.Multiline)]
    private static partial Regex StopTimeoutPattern();

    private async Task<(int ExitCode, string Output)> RunAsync(string script, string? status = null, string? argument = null, Dictionary<string, string>? environment = null)
    {
        // A copy without INFO beside it: in release mode log_debug writes into var, not /tmp/adwh-debug.log
        var scripts = Path.Combine(_work, "package", "scripts");

        if (!Directory.Exists(scripts))
        {
            Directory.CreateDirectory(scripts);

            foreach (var source in Directory.EnumerateFiles(Path.Combine(UiSourceAuditTests.SourceRoot(), "spk-project", "scripts")))
            {
                var copy = Path.Combine(scripts, Path.GetFileName(source));
                File.Copy(source, copy);
                // Kept executable, as in the package: preupgrade and preuninst run start-stop-status directly
                File.SetUnixFileMode(copy, File.GetUnixFileMode(source) | UnixFileMode.UserExecute);
            }
        }

        var startInfo = new ProcessStartInfo("bash") { RedirectStandardError = true, RedirectStandardOutput = true };
        startInfo.ArgumentList.Add(Path.Combine(scripts, script));

        if (argument is not null)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (status is not null)
        {
            startInfo.Environment["SYNOPKG_PKG_STATUS"] = status;
        }

        startInfo.Environment["SYNOPKG_PKGDEST"] = Target;
        startInfo.Environment["SYNOPKG_PKGVAR"] = Var;
        startInfo.Environment["SYNOPKG_TEMP_LOGFILE"] = PackageCenterMessage;
        // Nothing listens and nothing is declared, whatever the machine running the tests holds
        startInfo.Environment["ADWH_PROC_NET_TCP"] = Path.Combine(_work, "no-such-table");
        startInfo.Environment["ADWH_SERVICETOOL"] = Path.Combine(_work, "no-such-tool");

        foreach (var (name, value) in environment ?? [])
        {
            startInfo.Environment[name] = value;
        }
        // Inherited, it would take the scripts' log out of the test's folder
        startInfo.Environment.Remove("LOG_FILE");

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var log = Path.Combine(Var, "logs", "install.log");

        return (process.ExitCode, $"{await output}\n{await error}\n{(File.Exists(log) ? await File.ReadAllTextAsync(log) : String.Empty)}");
    }
}
