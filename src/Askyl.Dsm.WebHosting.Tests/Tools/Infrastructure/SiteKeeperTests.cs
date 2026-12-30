using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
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

    const string Bash = "/bin/bash";

    const int SiteOutputEventId = 2500002;

    const int UnknownEventId = 2500006;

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

        /// <summary>
        /// Every line, kept or not.
        /// </summary>
        public int Lines;

        /// <summary>
        /// Counts the lines without keeping them: a site can write them faster than the memory holds.
        /// </summary>
        public bool OnlyCounts { get; set; }

        /// <summary>
        /// Takes its time over each line, as a file does.
        /// </summary>
        public bool IsSlow { get; set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Interlocked.Increment(ref Lines);

            if (OnlyCounts)
            {
                return;
            }

            Entries.Enqueue((logLevel, eventId.Id, formatter(state, exception)));

            if (IsSlow)
            {
                Thread.Sleep(1);
            }
        }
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

    Process LaunchKeeper() => Launch(Bash, KeeperScript(), Folder);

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

    SiteCommand Script(string script, Dictionary<string, string>? environment = null, string program = Shell)
    {
        var path = Path.Combine(_root.FullName, $"my site {Guid.NewGuid():N}.sh");
        File.WriteAllText(path, script);
        return new(program, path, _root.FullName, environment ?? []);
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

        // Ubuntu's /bin/sh, dash, hides from its commands a variable it cannot name itself
        var site = keeper.Start(Script(
            """
            pwd -P; echo "home=$HOME"; echo "plain=$PLAIN"; env | grep '^Odd.Name='; echo "to stderr" >&2
            """,
            new() { ["PLAIN"] = "a b \"c\" $HOME 'd' é", ["Odd.Name"] = "x=y" }, Bash));

        await WaitAsync(site);
        await UntilAsync(() => Output.Count() == 5);

        Assert.Equal(0, site.ExitCode);
        Assert.EndsWith(_root.Name, Output.First(), StringComparison.Ordinal);
        Assert.Contains($"adwh-test: home={Path.Combine(Folder, SiteKeeper.HomeFolder)}", Output);
        Assert.Contains("adwh-test: plain=a b \"c\" $HOME 'd' é", Output);
        Assert.Contains("adwh-test: Odd.Name=x=y", Output);
        Assert.Contains("adwh-test: to stderr", Output);
    }

    [Fact]
    public async Task ASiteThatWritesWithoutEnd_DoesNotHoldWhoeverOpensItsKeeper()
    {
        // Its code can outlive the package. Read on the caller's thread, a pipe never empty held the interface's own start
        _log.IsSlow = true;
        var flood = Launch(Shell, "-c", "exec yes \"$1\" 1<> \"$2\"", "flood", new string('x', 100), Path.Combine(Folder, SiteKeeper.OutputPipe));
        await Task.Delay(300);

        var opening = Task.Run(Open);

        try
        {
            using var keeper = await opening.WaitAsync(TimeSpan.FromSeconds(3));
            await UntilAsync(() => Output.Any());
        }
        finally
        {
            flood.Kill();
        }
    }

    [Fact]
    public async Task AKeeperThatDoesNotExist_IsNotReady_WhateverTheSiteWrites()
    {
        // Each one the site announced ran a start again, in the interface's own log and past the restarts' limit
        using var keeper = Open();
        var arrivals = 0;
        keeper.Ready += (_, _) => arrivals++;

        await File.AppendAllTextAsync(Path.Combine(Folder, SiteKeeper.EventsPipe), $"ready {Int32.MaxValue}\n");
        await UntilAsync(() => !_log.Entries.IsEmpty);

        Assert.Equal(0, arrivals);
        Assert.Equal((LogLevel.Warning, UnknownEventId), _log.Entries.Select(entry => (entry.Level, entry.EventId)).Single());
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
    public async Task OutputWithoutEnd_LeavesTheInterfaceItsThreads()
    {
        // Read without a pause, two such sites held both threads of a small NAS
        const int linesPerRead = 9;
        _log.OnlyCounts = true;
        using var keeper = Open();
        Launch(Shell, "-c", "exec yes \"$1\" 1<> \"$2\"", "flood", new string('x', 1000), Path.Combine(Folder, SiteKeeper.OutputPipe));
        await UntilAsync(() => Volatile.Read(ref _log.Lines) > 0);
        var before = Volatile.Read(ref _log.Lines);
        var watch = Stopwatch.StartNew();

        await Task.Delay(500);

        // One read a millisecond at most, with room for a clock less exact than that
        Assert.InRange(Volatile.Read(ref _log.Lines) - before, 1, watch.ElapsedMilliseconds * linesPerRead * 2);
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
    [UnsupportedOSPlatform("windows")]
    public async Task ADeletedFolder_IsNotWaitedForWithoutEnd()
    {
        // The other sites are locked meanwhile, and the site can go on writing in it
        var endless = Path.Combine(_root.FullName, "rm");
        File.WriteAllText(endless, "#!/bin/sh\nexec sleep 5\n");
        File.SetUnixFileMode(endless, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var keepers = new SiteKeepers(NullLogger<SiteKeepers>.Instance, _ => NullLoggerFactory.Instance, _root.FullName) { DeleteTimeout = TimeSpan.FromMilliseconds(200), DeleteTool = endless };
        var folder = Directory.CreateDirectory(Path.Combine(_root.FullName, SiteKeepers.SitesFolder, "adwh-blog-1a2b")).FullName;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => keepers.DeleteFolderAsync("adwh-blog-1a2b"));

        // Out of the way all the same: no keeper comes back to it
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task ADeletionThatFails_SaysWhyInAFewWords()
    {
        // rm has a line for each file: a site closing a full folder to the package had them all in memory, then in the log
        var keepers = new SiteKeepers(NullLogger<SiteKeepers>.Instance, _ => NullLoggerFactory.Instance, _root.FullName);
        var closed = Directory.CreateDirectory(Path.Combine(_root.FullName, SiteKeepers.SitesFolder, "adwh-blog-1a2b", SiteKeeper.HomeFolder)).FullName;

        for (var file = 0; file < 500; file++)
        {
            File.WriteAllText(Path.Combine(closed, $"{new string('x', 200)}{file}"), String.Empty);
        }

        File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => keepers.DeleteFolderAsync("adwh-blog-1a2b"));

            Assert.InRange(failure.Message.Length, 100, 5000);
        }
        finally
        {
            File.SetUnixFileMode(Path.Combine(Directory.GetDirectories(Path.Combine(_root.FullName, SiteKeepers.SitesFolder)).Single(), SiteKeeper.HomeFolder), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task ADeletedFolder_TakesTheSitesLogsAlong_AndNothingElse()
    {
        var keepers = new SiteKeepers(NullLogger<SiteKeepers>.Instance, _ => NullLoggerFactory.Instance, _root.FullName);
        var kept = Path.Combine(Directory.CreateDirectory(Path.Combine(_root.FullName, "kept")).FullName, "websites.json");
        File.WriteAllText(kept, "{}");
        var home = Directory.CreateDirectory(Path.Combine(_root.FullName, SiteKeepers.SitesFolder, "adwh-blog-1a2b", SiteKeeper.HomeFolder)).FullName;
        Directory.CreateSymbolicLink(Path.Combine(home, "link"), Path.GetDirectoryName(kept)!);
        var other = Directory.CreateDirectory(Path.Combine(_root.FullName, SiteKeepers.SitesFolder, "adwh-shop-3c4d")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(_root.FullName, SiteKeepers.LogsFolder)).FullName;

        // The last one is the log of a site named "blog 1a2b"
        foreach (var name in (string[])["adwh-blog-1a2b-20261225.txt", "adwh-blog-1a2b-20261225_001.txt", "adwh-blog-1a2b-3c4d-20261225.txt"])
        {
            File.WriteAllText(Path.Combine(logs, name), String.Empty);
        }

        await keepers.DeleteFolderAsync("adwh-blog-1a2b");

        Assert.Equal([other], Directory.GetFileSystemEntries(Path.Combine(_root.FullName, SiteKeepers.SitesFolder)));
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
}
