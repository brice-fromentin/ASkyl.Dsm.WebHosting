using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;

/// <summary>
/// Runs the real keeper, site.sh, against the package's end of its pipes, as this account rather than one of a site's:
/// what separates the accounts is DSM's, and measured there. The sites are small shell scripts.
/// </summary>
[Trait("Category", "FileSystem")]
public sealed class SiteKeeperTests : IDisposable
{
    #region Constants

    const int PatienceSeconds = 20;

    const string Shell = "/bin/sh";

    const int SiteOutputEventId = 2500002;

    #endregion

    /// <summary>
    /// The site's own log; the pipes are read on their own threads.
    /// </summary>
    sealed class QueueLogger : ILogger, ILoggerFactory
    {
        public bool IsClosed { get; private set; }

        public ILogger CreateLogger(string categoryName) => this;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public void Dispose() => IsClosed = true;

        public ConcurrentQueue<(LogLevel Level, int EventId, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, eventId.Id, formatter(state, exception)));
    }

    readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("adwh keeper ");
    readonly QueueLogger _log = new();
    readonly List<Process> _keepers = [];

    // Named after the account, or the keeper refuses to run
    string Folder => Path.Combine(_root.FullName, Environment.UserName);

    public SiteKeeperTests()
    {
        Directory.CreateDirectory(Path.Combine(Folder, SiteKeeper.HomeFolder));
        SiteKeepers.CreatePipes(Folder);
    }

    public void Dispose()
    {
        foreach (var keeper in _keepers)
        {
            keeper.Kill(entireProcessTree: true);
            keeper.WaitForExit();
            keeper.Dispose();
        }

        _root.Delete(recursive: true);
    }

    static string KeeperScript([CallerFilePath] string thisFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "../../../spk-project/package/bin/site.sh"));

    SiteKeeper Open() => new(_log, "adwh-test", Folder);

    Process LaunchKeeper() => Launch("/bin/bash", KeeperScript(), Folder);

    /// <summary>
    /// Runs a program until the end of the test at most.
    /// </summary>
    Process Launch(string program, params string[] arguments)
    {
        var process = Process.Start(new ProcessStartInfo(program, arguments))!;
        _keepers.Add(process);
        return process;
    }

    async Task<SiteKeeper> OpenWithAKeeperAsync()
    {
        var keeper = Open();
        LaunchKeeper();
        await UntilAsync(() => keeper.IsReady);
        return keeper;
    }

    SiteCommand Script(string script, Dictionary<string, string>? environment = null)
    {
        var path = Path.Combine(_root.FullName, $"my site {Guid.NewGuid():N}.sh");
        File.WriteAllText(path, script);
        return new(Shell, path, _root.FullName, environment ?? []);
    }

    static async Task UntilAsync(Func<bool> condition)
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(PatienceSeconds));

        while (!condition())
        {
            await Task.Delay(20, patience.Token);
        }
    }

    static Task WaitAsync(IProcessHandle site) => site.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(PatienceSeconds)).Token);

    IEnumerable<string> Output => _log.Entries.Where(entry => entry.EventId == SiteOutputEventId).Select(entry => entry.Message);

    [Fact]
    public async Task ASite_GetsItsFolderItsHomeAndItsVariables_WhateverTheyHold()
    {
        using var keeper = await OpenWithAKeeperAsync();
        var site = keeper.Start(Script(
            """
            pwd -P; echo "home=$HOME"; echo "plain=$PLAIN"; env | grep '^Odd:Name='; echo "to stderr" >&2
            """,
            new() { ["PLAIN"] = "a b \"c\" $HOME 'd' é", ["Odd:Name"] = "x=y" }));

        await WaitAsync(site);
        await UntilAsync(() => Output.Count() == 5);

        Assert.Equal(0, site.ExitCode);
        Assert.EndsWith(_root.Name, Output.First(), StringComparison.Ordinal);
        Assert.Contains($"adwh-test: home={Path.Combine(Folder, SiteKeeper.HomeFolder)}", Output);
        Assert.Contains("adwh-test: plain=a b \"c\" $HOME 'd' é", Output);
        Assert.Contains("adwh-test: Odd:Name=x=y", Output);
        Assert.Contains("adwh-test: to stderr", Output);
    }

    [Fact]
    public async Task ASiteThatEnds_SaysSoWithItsCode_AndCanStartAgain()
    {
        using var keeper = await OpenWithAKeeperAsync();

        for (var run = 1; run <= 3; run++)
        {
            var site = keeper.Start(Script("exit 7"));
            await WaitAsync(site);

            Assert.Equal(7, site.ExitCode);
            Assert.True(site.HasExited);
        }

        Assert.True(keeper.IsReady);
    }

    [Fact]
    public async Task AVariableNamedAsOneOfTheScripts_HidesNoExit()
    {
        // "run" once replaced the script's own: the crash was reported for another run, and the site shown running
        using var keeper = await OpenWithAKeeperAsync();
        var names = (string[])["run", "folder", "site", "state", "UID"];
        var site = keeper.Start(Script("echo \"$run $folder\"; exit 7", names.ToDictionary(name => name, _ => "9")));

        await WaitAsync(site);

        Assert.Equal(7, site.ExitCode);
        await UntilAsync(() => Output.Contains("adwh-test: 9 9"));
    }

    [Fact]
    public async Task AStop_ReachesTheSite_WhichEndsByItself()
    {
        using var keeper = await OpenWithAKeeperAsync();
        var site = keeper.Start(Script("trap 'echo bye; exit 3' TERM; echo up; while :; do sleep 0.1; done"));
        await UntilAsync(() => Output.Any());

        site.SendGracefulShutdownSignal();
        await WaitAsync(site);

        Assert.Equal(3, site.ExitCode);
        await UntilAsync(() => Output.Contains("adwh-test: bye"));
    }

    [Fact]
    public async Task AKill_TakesTheSitesChildrenAlong()
    {
        using var keeper = await OpenWithAKeeperAsync();
        var site = keeper.Start(Script("trap '' TERM; sh -c 'trap \"\" TERM; echo $$; while :; do sleep 0.1; done' & wait"));
        await UntilAsync(() => Output.Any());
        var child = Int32.Parse(Output.First().Split(' ')[^1]);

        site.SendGracefulShutdownSignal();
        await Task.Delay(300);
        Assert.False(site.HasExited);

        site.Kill();
        await WaitAsync(site);

        Assert.Equal(137, site.ExitCode);
        await UntilAsync(() => !PosixCalls.ProcessExists(child));
    }

    [Fact]
    public async Task WithoutThePackage_NoSiteRuns_AndTheKeeperWaitsForItsReturn()
    {
        var before = await OpenWithAKeeperAsync();
        before.Start(Script("echo $$; while :; do sleep 0.1; done"));
        await UntilAsync(() => Output.Any());
        var orphan = Int32.Parse(Output.First().Split(' ')[^1]);

        // As the package's own end closes them
        before.Dispose();
        Assert.True(_log.IsClosed);
        await UntilAsync(() => !PosixCalls.ProcessExists(orphan));

        using var after = Open();
        await UntilAsync(() => after.IsReady);
        var site = after.Start(Script("exit 5"));
        await WaitAsync(site);
        Assert.Equal(5, site.ExitCode);
    }

    [Fact]
    public async Task ADismissedKeeper_Ends()
    {
        using var keeper = Open();
        var process = LaunchKeeper();
        await UntilAsync(() => keeper.IsReady);

        keeper.Dismiss();

        await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(PatienceSeconds)).Token);
        Assert.Equal(0, process.ExitCode);
        Assert.False(keeper.IsReady);
        Assert.Throws<IOException>(() => keeper.Start(Script("exit 0")));
    }

    [Fact]
    public async Task AKeeperThatTakesNoOrder_IsGone_AndHoldsNobodyUp()
    {
        // The site's account can stop its keeper and fill the pipe: the package's stop once waited there for ever
        using var keeper = Open();
        Launch(Shell, "-c", "echo \"ready $$\" 1<> \"$1\"; exec sleep 60", "deaf", Path.Combine(Folder, SiteKeeper.EventsPipe));
        await UntilAsync(() => keeper.IsReady);
        var site = keeper.Start(Script("exit 0"));
        Launch(Shell, "-c", "exec yes 1<> \"$1\"", "filler", Path.Combine(Folder, SiteKeeper.OrdersPipe));

        // Until the pipe is full, they are taken
        await Task.Run(() => UntilAsync(() => Record.Exception(site.SendGracefulShutdownSignal) is IOException)).WaitAsync(TimeSpan.FromSeconds(PatienceSeconds));

        Assert.False(keeper.IsReady);
        await Task.Run(keeper.Dismiss).WaitAsync(TimeSpan.FromSeconds(PatienceSeconds));
    }

    [Fact]
    public async Task ASecondKeeper_EndsTheFirstOnesSite()
    {
        // It kills the first keeper before it reports: nobody is left to say how the site ended
        using var keeper = await OpenWithAKeeperAsync();
        var site = keeper.Start(Script("sleep 30"));

        Launch(Shell, "-c", "echo \"ready $$\" 1<> \"$1\"; exec sleep 60", "second", Path.Combine(Folder, SiteKeeper.EventsPipe));

        await WaitAsync(site);
        Assert.Equal(SiteKeeper.UnknownExitCode, site.ExitCode);
        Assert.True(keeper.IsReady);
    }

    [Fact]
    public async Task WhatASiteLeavesInItsHome_StopsNoLaterKeeper()
    {
        // The keeper once read a file of its own there: a pipe in its place, and no keeper ever came again
        using var keeper = Open();
        var first = LaunchKeeper();
        await UntilAsync(() => keeper.IsReady);
        await WaitAsync(keeper.Start(Script("cd \"$HOME\" && rm -f .keeper && mkfifo .keeper")));
        first.Kill();
        await UntilAsync(() => !keeper.IsReady);

        LaunchKeeper();

        await UntilAsync(() => keeper.IsReady);
    }

    [Fact]
    public async Task AKeeperKilledByHand_IsSeenGone_ItsSiteWithIt()
    {
        using var keeper = Open();
        var process = LaunchKeeper();
        await UntilAsync(() => keeper.IsReady);
        var site = keeper.Start(Script("sleep 30"));

        process.Kill();
        process.WaitForExit();

        await UntilAsync(() => !keeper.IsReady && site.HasExited);
        Assert.Throws<IOException>(site.SendGracefulShutdownSignal);
        // Nobody reports it: whoever waits for the end, to restart the site, once waited for ever
        await WaitAsync(site);
        Assert.Equal(SiteKeeper.UnknownExitCode, site.ExitCode);
    }

    [Fact]
    public async Task WhatASiteWritesWhereItsKeeperReports_IsNotBelieved()
    {
        // Its account can write there: a run's end is taken only with that run's number, the rest is logged and dropped
        using var keeper = await OpenWithAKeeperAsync();
        var site = keeper.Start(Script($"for line in 'exit 99 0' 'exit' 'nonsense'; do echo \"$line\" 1<> '{Path.Combine(Folder, SiteKeeper.EventsPipe)}'; done; echo done; sleep 30"));

        await UntilAsync(() => Output.Any() && _log.Entries.Count(entry => entry.Level == LogLevel.Warning) == 2);

        Assert.False(site.HasExited);
        site.Kill();
    }

    [Theory]
    [InlineData(SiteKeeper.EventsPipe)]
    [InlineData(SiteKeeper.OrdersPipe)]
    public async Task ASitesFile_LinkedToAnothersPipe_TakesNothingFromIt(string pipe)
    {
        // The package reads each site's runtimeconfig.json, and may open what the site itself may not: its reader, given up
        // but still there, took the other site's orders and ends
        using var keeper = await OpenWithAKeeperAsync();
        var link = Path.Combine(_root.FullName, "App.runtimeconfig.json");
        File.CreateSymbolicLink(link, Path.Combine(Folder, pipe));

        Assert.Throws<IOException>(() => SiteFile.ReadAllText(link, 1000));

        for (var run = 1; run <= 5; run++)
        {
            var site = keeper.Start(Script("exit 7"));
            await WaitAsync(site);
            Assert.Equal(7, site.ExitCode);
        }
    }

    [Fact]
    public async Task EventsWithoutEnd_CostThePackageLittle()
    {
        // Read as fast as a site writes them, they took a whole core and every line of the log
        using var keeper = await OpenWithAKeeperAsync();
        Launch(Shell, "-c", "yes 1<> \"$1\"", "flood", Path.Combine(Folder, SiteKeeper.EventsPipe));
        await UntilAsync(() => _log.Entries.Any(entry => entry.Level == LogLevel.Warning));

        await Task.Delay(1000);

        // Ten reads of at most 64 bytes, two a line
        Assert.InRange(_log.Entries.Count(entry => entry.Level == LogLevel.Warning), 1, 1000);
    }

    [Fact]
    public async Task AnEndlessLine_IsCut()
    {
        using var keeper = await OpenWithAKeeperAsync();
        var site = keeper.Start(Script("head -c 200000 /dev/zero | tr '\\0' x; echo; echo after"));

        await WaitAsync(site);
        await UntilAsync(() => Output.Contains("adwh-test: after"));

        Assert.All(Output, line => Assert.True(line.Length < 10_000));
        Assert.Equal(200_000, Output.Sum(line => line.Count(character => character == 'x')));
    }

    [Fact]
    public async Task ADeletedFolder_TakesTheSitesLogsAlong_AndNothingElse()
    {
        var keepers = new SiteKeepers(NullLogger<SiteKeepers>.Instance, _ => NullLoggerFactory.Instance, _root.FullName);
        var kept = Path.Combine(Directory.CreateDirectory(Path.Combine(_root.FullName, "kept")).FullName, "websites.json");
        File.WriteAllText(kept, "{}");
        var home = Directory.CreateDirectory(Path.Combine(_root.FullName, SiteKeepers.SitesFolder, "adwh-blog-1a2b", SiteKeeper.HomeFolder)).FullName;
        Directory.CreateSymbolicLink(Path.Combine(home, "link"), Path.GetDirectoryName(kept)!);
        Directory.CreateDirectory(Path.Combine(_root.FullName, SiteKeepers.SitesFolder, "adwh-blog-1a2b.new", SiteKeeper.HomeFolder));
        var logs = Directory.CreateDirectory(Path.Combine(_root.FullName, SiteKeepers.LogsFolder)).FullName;

        // The last one is the log of a site named "blog 1a2b"
        foreach (var name in (string[])["adwh-blog-1a2b-20261225.txt", "adwh-blog-1a2b-20261225_001.txt", "adwh-blog-1a2b-3c4d-20261225.txt"])
        {
            File.WriteAllText(Path.Combine(logs, name), String.Empty);
        }

        await keepers.DeleteFolderAsync("adwh-blog-1a2b");

        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_root.FullName, SiteKeepers.SitesFolder)));
        Assert.True(File.Exists(kept));
        Assert.Equal(["adwh-blog-1a2b-3c4d-20261225.txt"], Directory.GetFiles(logs).Select(Path.GetFileName));
    }

    [Fact]
    public async Task AFolderTheSiteClosed_MakesRoomForANewOne()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // Deleted halfway, it stayed in place without its pipes, and passed for the folder of the account made again
        var keepers = new SiteKeepers(NullLogger<SiteKeepers>.Instance, _ => NullLoggerFactory.Instance, _root.FullName);
        var sites = Path.Combine(_root.FullName, SiteKeepers.SitesFolder);
        var closed = Directory.CreateDirectory(Path.Combine(sites, "adwh-blog-1a2b", SiteKeeper.HomeFolder, "closed"));
        File.WriteAllText(Path.Combine(closed.FullName, "key"), String.Empty);
        File.SetUnixFileMode(closed.FullName, UnixFileMode.None);

        try
        {
            await Assert.ThrowsAsync<IOException>(() => keepers.DeleteFolderAsync("adwh-blog-1a2b"));

            Assert.False(Directory.Exists(Path.Combine(sites, "adwh-blog-1a2b")));
        }
        finally
        {
            foreach (var left in Directory.GetDirectories(sites))
            {
                File.SetUnixFileMode(Path.Combine(left, SiteKeeper.HomeFolder, "closed"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    [Fact]
    public async Task WithoutAName_NoFolderIsDeleted()
    {
        // A site added before the accounts has none: its folder would be the one holding every site's
        var keepers = new SiteKeepers(NullLogger<SiteKeepers>.Instance, _ => NullLoggerFactory.Instance, _root.FullName);
        var other = Directory.CreateDirectory(Path.Combine(_root.FullName, SiteKeepers.SitesFolder, "adwh-blog-1a2b"));

        await Assert.ThrowsAsync<ArgumentException>(() => keepers.DeleteFolderAsync(String.Empty));

        Assert.True(Directory.Exists(other.FullName));
    }

    [Fact]
    public void WithoutAFolder_NoKeeperIsEverReady()
    {
        using var keeper = new SiteKeeper(_log, String.Empty, Path.Combine(_root.FullName, "missing"));

        Assert.False(keeper.IsReady);
        Assert.Throws<IOException>(() => keeper.Start(Script("exit 0")));
    }

    [Fact]
    public async Task TheKeeper_RefusesAnotherAccountsFolder()
    {
        var other = Directory.CreateDirectory(Path.Combine(_root.FullName, "adwh-other")).FullName;

        using var keeper = Process.Start(new ProcessStartInfo("/bin/bash", [KeeperScript(), other]))!;
        await keeper.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(PatienceSeconds)).Token);

        Assert.Equal(1, keeper.ExitCode);
        Assert.Empty(Directory.GetFileSystemEntries(other));
    }

    [Fact]
    public async Task ASite_InheritsNothingOfTheAdministratorWhoHadDsmRunItsTask()
    {
        // DSM runs the task with the environment of the web request, its session cookie in it, and with files of its own
        // open: the site could have acted as the administrator
        var task = Path.Combine(_root.FullName, "task.sh");
        var gone = Path.Combine(_root.FullName, "gone");
        File.WriteAllText(task, new SiteKeepers(NullLogger<SiteKeepers>.Instance, _ => NullLoggerFactory.Instance, _root.FullName).GetTaskScript("adwh-test")
            .Replace("/var/packages/AskylWebHosting/target/bin/site.sh", $"'{KeeperScript()}'", StringComparison.Ordinal)
            .Replace("/var/packages/AskylWebHosting/var/sites/adwh-test", $"'{Folder}'", StringComparison.Ordinal)
            // macOS has no setsid
            .Replace("setsid ", OperatingSystem.IsLinux() ? "setsid " : String.Empty, StringComparison.Ordinal));
        using var keeper = Open();

        // DSM's shell holds the cookie too: it lasts a little here, and the keeper must not come before it is gone
        var dsm = new ProcessStartInfo("/bin/bash", ["-c", $"exec 7<> \"$1\"; /bin/bash \"$1\"; sleep 0.5; touch \"$2\"", "dsm", task, gone]);
        dsm.Environment["HTTP_COOKIE"] = "id=secret";
        using var shell = Process.Start(dsm)!;
        await UntilAsync(() => keeper.IsReady);
        var early = !File.Exists(gone);

        try
        {
            var site = keeper.Start(Script("env | cut -d= -f1 | sort | tr '\\n' ' '; echo; (: <&7) 2>/dev/null && echo open || echo closed", new() { ["MINE"] = "1" }));
            await WaitAsync(site);
            await UntilAsync(() => Output.Count() == 2);
        }
        finally
        {
            keeper.Dismiss();
        }

        Assert.False(early);
        var inherited = Output.First().Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..];
        Assert.Contains("MINE", inherited);
        // What the shells set themselves, macOS's own included
        Assert.Empty(inherited.Except(["HOME", "MINE", "PATH", "PWD", "OLDPWD", "SHLVL", "_", "__CF_USER_TEXT_ENCODING"]));
        Assert.Equal("adwh-test: closed", Output.Last());
    }

    [Fact]
    public void FindProcesses_NamesThoseOfTheAccount_UnderAnyOfItsIds()
    {
        var processes = Path.Combine(_root.FullName, "proc");

        foreach (var (id, accounts) in new[] { ("1", "0\t0\t0\t0"), ("20", "1033\t1033\t1033\t1033"), ("21", "0\t0\t1033\t0"), ("22", "10330\t10330\t10330\t10330") })
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(processes, id)).FullName, "status"), $"Name:\t1033\nPid:\t{id}\nUid:\t{accounts}\nGid:\t1033\t1033\n");
        }

        // Ended between the listing and the reading, and what is no process
        Directory.CreateDirectory(Path.Combine(processes, "23"));
        Directory.CreateDirectory(Path.Combine(processes, "sys"));

        Assert.Equal([20, 21], SiteKeepers.FindProcesses(processes, 1033).Order());

        // Set to hide the other accounts' processes, /proc shows no first process: nothing found is then no answer
        Directory.Delete(Path.Combine(processes, "1"), recursive: true);
        Assert.Throws<IOException>(() => SiteKeepers.FindProcesses(processes, 1033));
    }

    [Fact]
    public void TheTask_ReachesThePackageThroughDsmsLinks_WhateverTheVolumesPath()
    {
        // DSM hands the package its var folder by its path on the volume: a task built on it looked for the keeper beside
        // that folder, found nothing, and said nothing
        var script = new SiteKeepers(NullLogger<SiteKeepers>.Instance, _ => NullLoggerFactory.Instance, "/volume1/@appdata/AskylWebHosting").GetTaskScript("adwh-blog-1a2b");

        Assert.Equal(
            "( [ -f /var/packages/AskylWebHosting/target/bin/site.sh ] || exit; while kill -0 $PPID; do sleep 0.05; done; exec env -i PATH=\"$PATH\" setsid nohup /bin/bash /var/packages/AskylWebHosting/target/bin/site.sh /var/packages/AskylWebHosting/var/sites/adwh-blog-1a2b ) < /dev/null > /dev/null 2>&1 &",
            script);
    }
}
