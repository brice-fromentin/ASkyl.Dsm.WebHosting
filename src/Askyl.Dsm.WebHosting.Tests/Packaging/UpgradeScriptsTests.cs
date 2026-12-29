using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Tests.Ui;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;

namespace Askyl.Dsm.WebHosting.Tests.Packaging;

/// <summary>
/// Runs the package's real scripts over a fake package and var folder, replacing target in an upgrade as DSM does.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed partial class UpgradeScriptsTests : IDisposable
{
    #region Constants

    private const string UserInstalled = "9.0.22";
    private const string Marker = "marker";

    /// <summary>
    /// servicetool's ServiceName: this package's section of adwh.sc, or another package's. servicetool writes one line
    /// per declaring service (measured): the probes take several names, space-separated.
    /// </summary>
    private const string ThisPackage = "adwh_http";

    private const string OtherPackage = "other_http";

    private static readonly string[] FrameworkFolders = ["host/fxr", "shared/Microsoft.NETCore.App", "shared/Microsoft.AspNetCore.App"];

    private static readonly string[] BundledArchiveNames = ["aspnetcore-runtime-linux-x64.tar.gz", "aspnetcore-runtime-linux-arm64.tar.gz", "aspnetcore-runtime-linux-arm.tar.gz"];

    /// <summary>
    /// A day of the application's own log.
    /// </summary>
    private const string ApplicationLogName = "adwh-20261218.txt";

    /// <summary>
    /// The inode /proc/net/tcp gives the socket listening on the interface's port, which its holder's fd folder links to.
    /// </summary>
    private const int SquatterSocketInode = 4242;

    /// <summary>
    /// The command line of a process squatting the interface's port, which the scripts name in their log.
    /// </summary>
    private const string SquatterName = "squatter.dll";

    private const string SquatterLoop = "while true; do sleep 0.2; done";

    private const string SquatterIgnoringTerm = "trap '' TERM; while true; do sleep 0.2; done";

    #endregion

    private readonly string _work = Directory.CreateTempSubdirectory("adwh-upgrade-").FullName;

    private string Target => Path.Combine(_work, "target");

    private string Var => Path.Combine(_work, "var");

    /// <summary>
    /// SYNOPKG_TEMP_LOGFILE: what Package Center shows the user when a script refuses.
    /// </summary>
    private string PackageCenterMessage => Path.Combine(_work, "package-center.txt");

    public void Dispose() => Directory.Delete(_work, true);

    [Theory]
    [InlineData("10.0.14", "10.0.15", false)]
    [InlineData("10.0.14", "11.0.0", true)]
    [InlineData("10.0.14", "10.0.14", true)]
    public async Task Upgrade_KeepsTheSitesTheLogsAndTheRuntimesInstalledFromTheApplication(string oldBundled, string newBundled, bool oldBundledKept)
    {
        // The old package, its runtime extracted, plus a site list, a day of logs and a runtime installed from the
        // application, through target/runtimes as the application installs it
        await InstallPackageAsync(oldBundled);
        await File.WriteAllTextAsync(Path.Combine(Var, "websites.json"), Marker);
        await File.WriteAllTextAsync(Path.Combine(Var, "logs", ApplicationLogName), Marker);

        foreach (var folder in FrameworkFolders)
        {
            Directory.CreateDirectory(Path.Combine(Target, "runtimes", folder, UserInstalled));
            await File.WriteAllTextAsync(Path.Combine(Target, "runtimes", folder, UserInstalled, Marker), UserInstalled);
        }

        await RunScriptAsync("preupgrade");
        // DSM replaces target: the link goes, not what it points to
        Directory.Delete(Target, true);
        await InstallPackageAsync(newBundled, "UPGRADE");
        await RunScriptAsync("postupgrade");

        var log = await File.ReadAllTextAsync(Path.Combine(Var, "logs", "install.log"));

        Assert.Equal(Marker, await File.ReadAllTextAsync(Path.Combine(Var, "websites.json")));
        Assert.Equal(Marker, await File.ReadAllTextAsync(Path.Combine(Var, "logs", ApplicationLogName)));

        foreach (var folder in FrameworkFolders)
        {
            var runtimes = Path.Combine(Target, "runtimes", folder);

            Assert.True(File.Exists(Path.Combine(runtimes, UserInstalled, Marker)), $"{folder}/{UserInstalled} lost\n{log}");
            Assert.True(Directory.Exists(Path.Combine(runtimes, newBundled)), $"{folder}/{newBundled} missing\n{log}");
            Assert.Equal(oldBundledKept, Directory.Exists(Path.Combine(runtimes, oldBundled)));
        }

        // Each version is handled once: the install log is what a deployment review reads
        Assert.Equal(oldBundledKept ? 0 : 1, log.Split($"Dropped shared/Microsoft.NETCore.App/{oldBundled},").Length - 1);
        Assert.Empty(BundledArchives());
        Assert.Equal(newBundled, (await File.ReadAllTextAsync(BundledVersionRecord)).Trim());
    }

    [Fact]
    public async Task PostInst_ExtractsTheBundledRuntimeIntoVar_AndLinksTargetToIt()
    {
        // In target, every upgrade took the runtimes with it. The link keeps runtimes/dotnet, the start script's, working,
        // and the package's folder it replaces takes the three bundled archives, about 144 MB, with it
        await InstallPackageAsync("10.0.16", "INSTALL");

        Assert.Equal(Path.Combine(Var, "runtimes"), new DirectoryInfo(Path.Combine(Target, "runtimes")).LinkTarget);
        Assert.True(File.Exists(Path.Combine(Var, "runtimes", "dotnet")));
        Assert.True(Directory.Exists(Path.Combine(Var, "runtimes", "shared", "Microsoft.AspNetCore.App", "10.0.16")));
        Assert.False(Directory.Exists(Path.Combine(Var, "runtimes", "downloads")));
        Assert.Equal("10.0.16", (await File.ReadAllTextAsync(BundledVersionRecord)).Trim());
    }

    [Fact]
    public async Task PostInst_KeepsTheLogsAndTheSiteListToTheirOwner()
    {
        // As an older release left them on the NAS, open to every account: the logs name accounts and client addresses,
        // the site list holds environment values
        var logs = Directory.CreateDirectory(Path.Combine(Var, "logs")).FullName;
        var sites = Path.Combine(Var, "websites.json");
        File.SetUnixFileMode(logs, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        await File.WriteAllTextAsync(sites, Marker);
        File.SetUnixFileMode(sites, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        await InstallPackageAsync("10.0.16", "UPGRADE");

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(logs));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(sites));
    }

    [Theory]
    [InlineData("UNINSTALL", false)]
    [InlineData("UPGRADE", true)]
    public async Task PostUninst_EmptiesVar_OnlyOnAnUninstall(string status, bool kept)
    {
        // DSM keeps var on an uninstall (measured): the runtimes installed from the application, hundreds of MB, would
        // stay. An upgrade runs the old package's postuninst too, and var then holds what the new package keeps
        await InstallPackageAsync("10.0.16");
        await File.WriteAllTextAsync(Path.Combine(Var, "websites.json"), Marker);
        await File.WriteAllTextAsync(Path.Combine(Var, "logs", ApplicationLogName), Marker);
        await File.WriteAllTextAsync(Path.Combine(Var, ".hidden"), Marker);
        string[] state = [Path.Combine(Var, "websites.json"), Path.Combine(Var, "logs", ApplicationLogName), Path.Combine(Var, "runtimes", "dotnet"), Path.Combine(Var, ".hidden")];

        var (exitCode, output) = await RunAsync("postuninst", status);

        Assert.True(exitCode == 0, output);
        Assert.All(state, path => Assert.Equal(kept, File.Exists(path)));
        Assert.Equal(kept, Directory.EnumerateFileSystemEntries(Var).Any());
    }

    [Fact]
    public async Task PostUninst_EmptiesVar_ThroughALink()
    {
        // DSM's /var/packages/<package>/var is a link to the volume's @appdata: find, without -H, would list nothing there
        await InstallPackageAsync("10.0.16");
        await File.WriteAllTextAsync(Path.Combine(Var, ".hidden"), Marker);
        var link = Path.Combine(_work, "var-link");
        Directory.CreateSymbolicLink(link, Var);

        var (exitCode, output) = await RunAsync("postuninst", "UNINSTALL", environment: new() { ["SYNOPKG_PKGVAR"] = link });

        Assert.True(exitCode == 0, output);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Var));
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
        Assert.Equal(!installs, File.Exists(PackageCenterMessage) && (await File.ReadAllTextAsync(PackageCenterMessage)).Contains($"Port {WebSiteConstants.ReservedPortFirst}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PreInst_ReadsServicetoolsAnswer_WhateverItsExitCode()
    {
        // Under pipefail a non-zero exit would fail the pipeline that matched: measured 0 on DSM 7.2.2, unknown elsewhere
        var (exitCode, output) = await RunAsync("preinst", "INSTALL", environment: PortProbes(listened: false, declared: true, OtherPackage, servicetoolExitCode: 1));

        Assert.True(exitCode != 0, output);
        Assert.True(File.Exists(PackageCenterMessage), output);
        Assert.Contains($"Port {WebSiteConstants.ReservedPortFirst}", await File.ReadAllTextAsync(PackageCenterMessage), StringComparison.Ordinal);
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
        Assert.Equal(!upgrades, File.Exists(PackageCenterMessage) && (await File.ReadAllTextAsync(PackageCenterMessage)).Contains($"Port {WebSiteConstants.ReservedPortFirst}", StringComparison.Ordinal));
    }

    [Fact]
    public void Stop_WaitsLongerThanTheHostGivesItsSites()
    {
        // Copied by hand into the script: raising the site maximum without it would bring the early kill back
        var script = File.ReadAllText(Path.Combine(UiSourceAuditTests.SourceRoot(), "spk-project", "scripts", "start-stop-status"));
        var match = StopTimeoutPattern().Match(script);

        Assert.True(match.Success, "STOP_TIMEOUT_SECONDS not found");
        Assert.True(Int32.Parse(match.Groups[1].Value) > WebSiteConstants.MaxProcessTimeoutSeconds + Program.HostShutdownMarginSeconds);
    }

    [Fact]
    public async Task Stop_WaitsForTheHostToFinish_RatherThanKillingIt()
    {
        // The host stops its sites within their own timeouts: killed after 2 s, none got its graceful shutdown
        var finished = Path.Combine(_work, "finished");
        // The dll's name in its command line, as the interface's: stop signals no other process
        var startInfo = new ProcessStartInfo("bash") { ArgumentList = { "-c", $"trap 'sleep 3; touch \"{finished}\"; exit 0' TERM; while true; do sleep 0.2; done", "Askyl.Dsm.WebHosting.Ui.dll" } };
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
    public async Task Stop_WhenNothingRuns_Succeeds(bool stalePidFile)
    {
        // Stopping what is stopped is done, not failed: an interface that crashed must still stop cleanly
        var pidFile = Path.Combine(Var, "admin-ui.pid");

        if (stalePidFile)
        {
            using var ended = Process.Start("true");
            await ended.WaitForExitAsync();
            Directory.CreateDirectory(Var);
            await File.WriteAllTextAsync(pidFile, ended.Id.ToString());
        }

        var (exitCode, output) = await RunAsync("start-stop-status", argument: "stop");

        Assert.True(exitCode == 0, output);
        Assert.False(File.Exists(pidFile), output);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("stop")]
    [InlineData("start")]
    public async Task APidFileNamingAnotherProcess_IsNotTakenForTheInterface(string command)
    {
        // var keeps the PID file across a power cut, when its number may name another process: taken for the interface,
        // it kept start from starting, had status answer running, and stop signal a stranger
        var pidFile = Path.Combine(Var, "admin-ui.pid");
        using var stranger = Process.Start(new ProcessStartInfo("sleep", "30"))!;

        try
        {
            Directory.CreateDirectory(Var);
            await File.WriteAllTextAsync(pidFile, stranger.Id.ToString());

            // The fake interface exits at once: the start fails, and removes the PID file it wrote
            var (exitCode, output) = command == "start"
                ? await StartWithFakeDotnetAsync("exit 1")
                : await RunAsync("start-stop-status", argument: command);

            Assert.False(stranger.HasExited, output);
            // status only answers: start and stop remove the stale file
            Assert.Equal(command == "status", File.Exists(pidFile));

            if (command == "status")
            {
                Assert.NotEqual(0, exitCode);
            }
        }
        finally
        {
            if (!stranger.HasExited)
            {
                stranger.Kill();
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Status_Answers_WithoutDeletingThePidFile(bool running)
    {
        // A question deletes nothing: a wrong "no" for a live interface would lose the only record of it
        var pidFile = Path.Combine(Var, "admin-ui.pid");
        // The dll's name in its command line, as the interface's
        using var process = Process.Start(new ProcessStartInfo("bash") { ArgumentList = { "-c", "while true; do sleep 0.2; done", "Askyl.Dsm.WebHosting.Ui.dll" } })!;

        try
        {
            if (!running)
            {
                process.Kill();
                await process.WaitForExitAsync();
            }

            Directory.CreateDirectory(Var);
            await File.WriteAllTextAsync(pidFile, process.Id.ToString());

            var (exitCode, output) = await RunAsync("start-stop-status", argument: "status");

            Assert.True(running == (exitCode == 0), output);
            Assert.True(File.Exists(pidFile), $"status deleted the PID file\n{output}");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    [Fact]
    public async Task ThePidCheck_ReadsTheWholeCommandLine_WhenPsCutsItToColumns()
    {
        // DSM's procps-ng cuts ps output to COLUMNS even into a pipe, unless given -ww (measured); this ps does the same
        // over the real one, which on macOS never cuts
        var realPs = Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator).Select(folder => Path.Combine(folder, "ps")).First(File.Exists);
        var bin = Directory.CreateDirectory(Path.Combine(_work, "bin")).FullName;
        var ps = Path.Combine(bin, "ps");
        await File.WriteAllTextAsync(ps, $"""
            #!/bin/bash
            out=$("{realPs}" "$@") || exit
            case " $* " in *" -ww "*) echo "$out" ;; *) echo "$out" | cut -c "1-$COLUMNS" ;; esac
            """);
        File.SetUnixFileMode(ps, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Dictionary<string, string> narrow = new() { ["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"), ["COLUMNS"] = "40" };
        // The dll's name past column 40, as in the interface's own command line
        using var host = Process.Start(new ProcessStartInfo("bash") { ArgumentList = { "-c", "while true; do sleep 0.2; done", "Askyl.Dsm.WebHosting.Ui.dll" } })!;

        try
        {
            Directory.CreateDirectory(Var);
            await File.WriteAllTextAsync(Path.Combine(Var, "admin-ui.pid"), host.Id.ToString());

            var (status, statusOutput) = await RunAsync("start-stop-status", argument: "status", environment: narrow);
            var (_, stopOutput) = await RunAsync("start-stop-status", argument: "stop", environment: narrow);

            Assert.True(status == 0, $"status took the live interface for stopped\n{statusOutput}");
            Assert.True(host.WaitForExit(TimeSpan.FromSeconds(5)), $"stop left the interface running\n{stopOutput}");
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
    public async Task Start_TellsTheApplicationWhereVarIs()
    {
        // Where websites.json and the logs live, kept across upgrades; without it the application keeps them in target
        var seen = Path.Combine(_work, "var-seen");
        var (exitCode, output) = await StartWithFakeDotnetAsync($"echo \"${ApplicationConstants.VarDirectoryVariable}\" > \"{seen}\"; exit 1");

        Assert.True(File.Exists(seen), output);
        Assert.Equal(Var, (await File.ReadAllTextAsync(seen)).Trim());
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
    public async Task Start_WhileTheInterfaceRuns_SucceedsWithoutStartingASecondOne()
    {
        // Starting what runs succeeds, as stopping what is stopped does: start answered 1, a failure, for a running interface
        var pidFile = Path.Combine(Var, "admin-ui.pid");
        var started = Path.Combine(_work, "started");
        // The dll's name in its command line, as the interface's
        using var running = Process.Start(new ProcessStartInfo("bash") { ArgumentList = { "-c", "while true; do sleep 0.2; done", "Askyl.Dsm.WebHosting.Ui.dll" } })!;

        try
        {
            Directory.CreateDirectory(Var);
            await File.WriteAllTextAsync(pidFile, running.Id.ToString());

            var (exitCode, output) = await StartWithFakeDotnetAsync($"touch \"{started}\"");

            Assert.True(exitCode == 0, output);
            Assert.False(File.Exists(started), output);
            Assert.Equal(running.Id.ToString(), await File.ReadAllTextAsync(pidFile));
        }
        finally
        {
            running.Kill();
        }
    }

    [Fact]
    public async Task Start_WhileAnotherServiceHoldsThePort_RefusesWithoutStartingAnything()
    {
        var started = Path.Combine(_work, "started");
        var (exitCode, output) = await StartWithFakeDotnetAsync($"touch \"{started}\"", PortProbes(listened: true, declared: false, OtherPackage));

        Assert.NotEqual(0, exitCode);
        Assert.False(File.Exists(started), output);
        Assert.Contains(WebSiteConstants.ReservedPortFirst.ToString(), await File.ReadAllTextAsync(PackageCenterMessage), StringComparison.Ordinal);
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

    [Theory]
    // A hosted site's code, which took the port while the interface was down: stopped, even when it ignores TERM
    [InlineData(true, SquatterLoop, SquatterName, true)]
    [InlineData(true, SquatterIgnoringTerm, SquatterName, true)]
    // Another user's service, or the interface itself without its PID file: left alone, and the start refuses as before
    [InlineData(false, SquatterLoop, SquatterName, false)]
    [InlineData(true, SquatterLoop, "Askyl.Dsm.WebHosting.Ui.dll", false)]
    public async Task Start_StopsAPortSquatter_OnlyOfThePackagesOwnUser_AndNeverTheInterface(bool ownUser, string loop, string name, bool stopped)
    {
        // A site runs as the package user: its code could kill the interface and listen in its place, where DSM's /adwh
        // alias sends administrators, and the start refused while it held the port, so it stayed until someone used SSH
        using var holder = Process.Start(new ProcessStartInfo("bash") { ArgumentList = { "-c", loop, name } })!;
        using var bystander = Process.Start(new ProcessStartInfo("sleep", "30"))!;

        try
        {
            var (probes, listening, live) = await HoldThePortAsync(holder, bystander, ownUser);
            var started = Path.Combine(_work, "started");

            // The interface, once started, listens: its table appears
            var (exitCode, output) = await RunWhileHoldingAsync(StartWithFakeDotnetAsync($"touch \"{started}\"; cp \"{listening}\" \"{live}\"; exec sleep 30", probes), holder, live);
            var serviceLog = await File.ReadAllTextAsync(Path.Combine(Var, "logs", "service.log"));

            Assert.True(stopped == holder.HasExited, serviceLog);
            Assert.True(stopped == (exitCode == 0), serviceLog);
            Assert.Equal(stopped, File.Exists(started));
            Assert.False(bystander.HasExited, serviceLog);

            if (stopped)
            {
                // Named, so the site whose code did it can be found
                Assert.Contains(name, serviceLog, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains(WebSiteConstants.ReservedPortFirst.ToString(), await File.ReadAllTextAsync(PackageCenterMessage), StringComparison.Ordinal);
            }
        }
        finally
        {
            KillStartedProcess();

            foreach (var process in new[] { holder, bystander }.Where(process => !process.HasExited))
            {
                process.Kill();
            }
        }
    }

    [Theory]
    // A hosted site's code holding the port refused an upgrade, or a fresh install after an uninstall, until someone used
    // SSH: stopped, as a start stops it, even when it ignores TERM
    [InlineData("preupgrade", "UPGRADE", true, SquatterLoop, true)]
    [InlineData("preinst", "INSTALL", true, SquatterIgnoringTerm, true)]
    // Another user's service: left alone, and the script refuses as before
    [InlineData("preupgrade", "UPGRADE", false, SquatterLoop, false)]
    [InlineData("preinst", "INSTALL", false, SquatterLoop, false)]
    public async Task UpgradeAndInstall_StopAPortSquatter_OnlyOfThePackagesOwnUser(string script, string status, bool ownUser, string loop, bool stopped)
    {
        using var holder = Process.Start(new ProcessStartInfo("bash") { ArgumentList = { "-c", loop, SquatterName } })!;
        using var bystander = Process.Start(new ProcessStartInfo("sleep", "30"))!;

        try
        {
            var (probes, _, live) = await HoldThePortAsync(holder, bystander, ownUser);

            var (exitCode, output) = await RunWhileHoldingAsync(RunAsync(script, status, environment: probes), holder, live);

            Assert.True(stopped == holder.HasExited, output);
            Assert.True(stopped == (exitCode == 0), output);
            Assert.False(bystander.HasExited, output);

            if (stopped)
            {
                // Named in the script's log, so the site whose code did it can be found
                Assert.Contains(SquatterName, output, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains($"Port {WebSiteConstants.ReservedPortFirst}", await File.ReadAllTextAsync(PackageCenterMessage), StringComparison.Ordinal);
            }
        }
        finally
        {
            foreach (var process in new[] { holder, bystander }.Where(process => !process.HasExited))
            {
                process.Kill();
            }
        }
    }

    /// <summary>
    /// <paramref name="holder"/> listening on the interface's port as /proc shows it: the table names the socket's owner,
    /// this user or another, and its inode, the holder's fd folder links to that inode; <paramref name="bystander"/> holds
    /// another socket. Returns the probes, the listening table, and the copy the scripts read, live.
    /// </summary>
    private async Task<(Dictionary<string, string> Probes, string Listening, string Live)> HoldThePortAsync(Process holder, Process bystander, bool ownUser)
    {
        var uid = Int64.Parse(await CurrentUserIdAsync());
        var listening = PortProbes(listened: true, declared: false, OtherPackage, uid: (ownUser ? uid : uid + 1).ToString(), inode: SquatterSocketInode)["ADWH_PROC_NET_TCP"];
        var live = Path.Combine(_work, "proc-net-tcp-live");
        File.Copy(listening, live);
        var proc = Path.Combine(_work, "proc");
        File.CreateSymbolicLink(Path.Combine(Directory.CreateDirectory(Path.Combine(proc, holder.Id.ToString(), "fd")).FullName, "3"), $"socket:[{SquatterSocketInode}]");
        File.CreateSymbolicLink(Path.Combine(Directory.CreateDirectory(Path.Combine(proc, bystander.Id.ToString(), "fd")).FullName, "3"), $"socket:[{SquatterSocketInode + 1}]");

        return (new() { ["ADWH_PROC_NET_TCP"] = live, ["ADWH_PROC_DIR"] = proc }, listening, live);
    }

    /// <summary>
    /// Waits for <paramref name="run"/>, deleting the live table once <paramref name="holder"/> dies, as the kernel frees
    /// the port.
    /// </summary>
    private static async Task<(int ExitCode, string Output)> RunWhileHoldingAsync(Task<(int ExitCode, string Output)> run, Process holder, string live)
    {
        await Task.WhenAny(holder.WaitForExitAsync(), run);

        if (holder.HasExited)
        {
            File.Delete(live);
        }

        return await run;
    }

    private static async Task<string> CurrentUserIdAsync()
    {
        using var id = Process.Start(new ProcessStartInfo("id", "-u") { RedirectStandardOutput = true })!;
        var output = await id.StandardOutput.ReadToEndAsync();
        await id.WaitForExitAsync();

        return output.Trim();
    }

    /// <summary>
    /// Runs start with a dotnet that runs <paramref name="body"/> instead of the interface.
    /// </summary>
    private async Task<(int ExitCode, string Output)> StartWithFakeDotnetAsync(string body, Dictionary<string, string>? probes = null)
    {
        Directory.CreateDirectory(Path.Combine(Target, "admin-ui"));
        await File.WriteAllTextAsync(Path.Combine(Target, "admin-ui", "Askyl.Dsm.WebHosting.Ui.dll"), String.Empty);
        // Where the package's own runtime is, not on PATH: DSM's /usr/local/bin link did not reach it once target/runtimes
        // became a link, and the start failed with ENOENT (vDSM, DSM 7.2.2)
        var runtimes = Directory.CreateDirectory(Path.Combine(Target, "runtimes")).FullName;
        var dotnet = Path.Combine(runtimes, "dotnet");
        await File.WriteAllTextAsync(dotnet, $"#!/bin/bash\n{body}\n");
        File.SetUnixFileMode(dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var environment = probes ?? [];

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

    private string BundledVersionRecord => Path.Combine(Var, "runtimes", "bundled-version");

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
    private Dictionary<string, string> PortProbes(bool listened, bool declared, string owner, int servicetoolExitCode = 0, string uid = "1026", int inode = 1)
    {
        var table = Path.Combine(_work, "proc-net-tcp");
        var adminPort = $"{WebSiteConstants.ReservedPortFirst:X4}";
        File.WriteAllLines(table,
        [
            "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode",
            $"   0: 0100007F:{(listened ? adminPort : "1BD0")} 00000000:0000 0A 00000000:00000000 00:00000000 00000000  {uid}        0 {inode} 1",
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
        // A copy of the scripts, so a run leaves nothing beside the package's own files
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
        startInfo.Environment["ADWH_PROC_DIR"] = Path.Combine(_work, "no-such-proc");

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
