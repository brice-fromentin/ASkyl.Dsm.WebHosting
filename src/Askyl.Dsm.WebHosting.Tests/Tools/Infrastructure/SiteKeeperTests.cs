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

    #endregion

    /// <summary>
    /// The pipes are read on their own threads.
    /// </summary>
    sealed class QueueLogger : ILogger<SiteKeeper>
    {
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

    Process LaunchKeeper()
    {
        var keeper = Process.Start(new ProcessStartInfo("/bin/bash", [KeeperScript(), Folder]))!;
        _keepers.Add(keeper);
        return keeper;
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

    IEnumerable<string> Output => _log.Entries.Where(entry => entry.EventId == SiteKeeper.SiteOutputEventId).Select(entry => entry.Message);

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
        var exited = 0;

        for (var run = 1; run <= 3; run++)
        {
            var site = keeper.Start(Script("exit 7"));
            site.Exited += (_, _) => Interlocked.Increment(ref exited);
            await WaitAsync(site);

            Assert.Equal(7, site.ExitCode);
            Assert.True(site.HasExited);
            await UntilAsync(() => exited == run);
        }

        Assert.True(keeper.IsReady);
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
    public async Task ASecondKeeper_ReplacesTheFirst_AndItsSite()
    {
        using var keeper = Open();
        var first = LaunchKeeper();
        await UntilAsync(() => keeper.IsReady);
        var site = keeper.Start(Script("echo $$; while :; do sleep 0.1; done"));
        await UntilAsync(() => Output.Any());
        var orphan = Int32.Parse(Output.First().Split(' ')[^1]);

        LaunchKeeper();

        // Nobody reported its end: the keeper that would have is gone
        await WaitAsync(site);
        Assert.Equal(SiteKeeper.UnknownExitCode, site.ExitCode);
        await UntilAsync(() => first.HasExited && !PosixCalls.ProcessExists(orphan) && keeper.IsReady);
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
    public void TheTask_ReachesThePackageThroughDsmsLinks_WhateverTheVolumesPath()
    {
        // DSM hands the package its var folder by its path on the volume: a task built on it looked for the keeper beside
        // that folder, found nothing, and said nothing
        var script = new SiteKeepers(NullLogger<SiteKeepers>.Instance, NullLoggerFactory.Instance, "/volume1/@appdata/AskylWebHosting").GetTaskScript("adwh-blog-1a2b");

        Assert.Equal(
            "( [ ! -f /var/packages/AskylWebHosting/target/bin/site.sh ] || exec setsid nohup /bin/bash /var/packages/AskylWebHosting/target/bin/site.sh /var/packages/AskylWebHosting/var/sites/adwh-blog-1a2b ) < /dev/null > /dev/null 2>&1 &",
            script);
    }
}
